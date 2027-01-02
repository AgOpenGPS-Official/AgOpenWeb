#if ENABLEPCANTC
using System.Runtime.InteropServices;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using SharpIsoTerm;

namespace AgOpenWeb.VirtualTerminal;

// PCAN and AgIsoStack++ are both serviced by the stack thread. The GPS loop
// only publishes the latest values, so a blocked driver cannot stall guidance.
internal sealed class PcanController : IEmbeddedTaskController, IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Frame
    {
        public uint Id;
        public byte Type, Length;
        public ulong Data;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("PCANBasic.dll")] private static extern uint CAN_Initialize(ushort channel, ushort baud, byte type, uint port, ushort interrupt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("PCANBasic.dll")] private static extern uint CAN_Uninitialize(ushort channel);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("PCANBasic.dll")] private static extern uint CAN_GetValue(ushort channel, byte parameter, out uint value, uint size);

    public static IEnumerable<string> AvailablePorts()
    {
        var result = new List<string>();
        try
        {
            for (int i = 1; i <= 8; ++i)
                if (CAN_GetValue((ushort)(0x50 + i), 0x0D, out var condition, 4) == 0 && (condition & 1) != 0)
                    result.Add($"PCAN-USB {i}");
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return result;
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("PCANBasic.dll")] private static extern uint CAN_Read(ushort channel, out Frame frame, IntPtr time);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("PCANBasic.dll")] private static extern uint CAN_Write(ushort channel, ref Frame frame);
    [DllImport("isoshim")] private static extern int isoshim_tc_start([MarshalAs(UnmanagedType.LPUTF8Str)] string directory, string language);
    [DllImport("isoshim")] private static extern void isoshim_tc_stop();
    [DllImport("isoshim")] private static extern int isoshim_tc_tick(int request, ulong desired, int speed, uint distance,
        out ulong name, out int clients, out int count, out int enabled, out ulong actual, [Out] byte[] pool, int capacity);

    private readonly UdpCommunicationService udp;
    private readonly ushort channel;
    private readonly string language;
    private readonly Action<string> failure;
    private readonly byte[] pool = new byte[1048576];
    private readonly object gate = new();
    private IsobusStatus status;
    private long lastStatus, lastSections, lastSpeed;
    private ulong desired;
    private int request = -1, speed;
    private uint distance;
    private bool started, failed, opened;
    public VirtualTerminalStack? Stack { get; set; }
    public IsobusStatus Status
    {
        get { lock (gate) return Environment.TickCount64 - lastStatus < 1000 ? status : default; }
    }

    public PcanController(UdpCommunicationService udp, int index, string language,
        Action<string> failure)
    {
        this.udp = udp;
        this.language = language;
        this.failure = failure;
        channel = (ushort)(0x50 + index);
        var result = CAN_Initialize(channel, 0x011C, 0, 0, 0);
        if (result != 0) throw new IOException($"PCAN-USB {index}, 250 kbit/s: 0x{result:X}");
        opened = true;
        udp.EmbeddedController = this;
    }

    public void SetSections(ulong sections)
    {
        lock (gate) { desired = sections; lastSections = Environment.TickCount64; }
    }
    public void RequestControl(bool enabled)
    {
        lock (gate) request = enabled ? 1 : 0;
    }
    public void SetValue(ushort ddi, int value)
    {
        lock (gate)
        {
            if (ddi == 397) { speed = value; lastSpeed = Environment.TickCount64; }
            if (ddi == 597) distance = (uint)Math.Max(0, value);
        }
    }

    private void Fail(string reason)
    {
        if (failed) return;
        failed = true;
        lock (gate) status = default;
        failure(reason);
    }

    public void Send(int bus, uint id, ReadOnlySpan<byte> data, bool extended)
    {
        if (failed || !opened || bus != 0 || !extended) return;
        var frame = new Frame { Id = id, Type = 2, Length = (byte)data.Length };
        data.CopyTo(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref frame.Data, 1)));
        var result = CAN_Write(channel, ref frame);
        if (result != 0) Fail($"PCAN TX 0x{result:X}");
    }

    public void Step()
    {
        if (failed) return;
        try
        {
            if (!started)
            {
                started = isoshim_tc_start(Path.Combine(AppDataRoot.Documents, "TcPools"), language) == 1;
                if (!started) { Fail("TC initialization failed"); return; }
            }
            for (int i = 0; i < 256; i++)
            {
                uint result = CAN_Read(channel, out var frame, IntPtr.Zero);
                if (result == 0x20) break; // PCAN_ERROR_QRCVEMPTY
                if (result != 0) { Fail($"PCAN RX 0x{result:X}"); return; }
                if (frame.Type != 2 || frame.Length > 8) continue;
                var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref frame.Data, 1));
                Stack!.Receive(frame.Id, bytes[..frame.Length]);
            }
            long now = Environment.TickCount64;
            int command, velocity;
            uint trip;
            ulong sections;
            lock (gate)
            {
                command = request;
                request = -1;
                sections = now - lastSections < 500 ? desired : 0;
                velocity = now - lastSpeed < 500 ? speed : 0;
                trip = distance;
            }
            int length = isoshim_tc_tick(command, sections, velocity, trip, out _,
                out int clients, out int count, out int enabled, out ulong actual, pool, pool.Length);
            if (length < 0) return;
            lock (gate)
            {
                status = new IsobusStatus(true, enabled != 0, count, clients, actual);
                lastStatus = now;
            }
        }
        catch (Exception ex) { Fail(ex.GetBaseException().Message); }
    }

    public void Stop()
    {
        if (started)
        {
            isoshim_tc_stop();
            started = false;
        }
        Dispose();
    }

    public void Dispose()
    {
        if (!opened) return;
        opened = false;
        if (ReferenceEquals(udp.EmbeddedController, this)) udp.EmbeddedController = null;
        CAN_Uninitialize(channel);
    }
}
#endif
