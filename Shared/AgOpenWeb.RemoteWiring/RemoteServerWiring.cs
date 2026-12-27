// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using System.Threading.Tasks;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.RemoteWiring;

public static partial class RemoteServerWiring
{
    // Wire the RemoteServer's command handler, Tier-2 gating, authority/failsafe
    // hooks, and every state projector to a live MainViewModel. Shared by every
    // head (WebBackend) and the headless host (HeadlessHost). All of them inject the
    // single-thread HostLoopDispatcher as IUiDispatcher, resolved below.
    // See Plans/Completed/WEBUI_MIGRATION_PLAN.md Phase 10.
    public static void Wire(
        AgOpenWeb.RemoteServer.RemoteServerHost server,
        AgOpenWeb.ViewModels.MainViewModel vm,
        IServiceProvider services,
        IConfigurationService configService,
        IBoundaryImageryCapture imageryCapture)
    {
        // "UI thread" marshaller: the HostLoopDispatcher (the dedicated host-loop thread).
        var dispatcher = services.GetRequiredService<IUiDispatcher>();

        // AgShareRemote marshals its async cloud-op results back to the UI thread via
        // this dispatcher (this backend's; let go when it stops).
        AgShareRemote.Ui = dispatcher;

        // Send Report: the outbox retries reports queued while offline, from now on.
        BugReportRemote.Start(services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>(), dispatcher,
            services.GetService<AgOpenWeb.Services.Network.INetworkWatcher>());

        // The statics above hold this backend: they let go of it when it stops, or it stays
        // alive after Exit, and on Android, where the process outlives the backend, beside the
        // next one (BACKEND-NOT-FREED-AFTER-EXIT); the next backend then wires its own.
        server.Stopped += () =>
        {
            WebBackend.StopServices(services, vm); // the view model's loops, then the services
            if (ReferenceEquals(AgShareRemote.Ui, dispatcher)) AgShareRemote.Ui = null;
            BugReportRemote.Stop();
        };

        // Alert sounds play on the CLIENT, not the host (a headless box has no speaker).
        // The gating-aware WebClientAudioService raises an effect; forward it to clients.
        if (services.GetService<IAudioService>() is AgOpenWeb.Services.Audio.WebClientAudioService audio)
            audio.EffectTriggered += effect => server.PlaySound(effect);

        // Was the App instance field _remoteWizardActive; now a captured local
        // shared by the command-handler and wizard-projector closures below.
        bool wizardActive = false;

                    // The ISOBUS virtual terminal (VT card), when this head has one.
                    var vt = services.GetService<IVirtualTerminalService>();
                    var tcUdp = services.GetRequiredService<IUdpCommunicationService>();
                    var tcService = services.GetRequiredService<IIsobusTaskControllerService>();
                    var toolStore = configService.Store;
                    var connectedImplements = new System.Collections.Generic.Dictionary<string, AgOpenWeb.Services.Isobus.IsobusImplementAnnouncement>();
                    var toolOffers = new System.Collections.Generic.Queue<(AgOpenWeb.Services.Isobus.IsobusImplementAnnouncement Offer,
                        AgOpenWeb.Services.Isobus.IsobusToolGeometry? Geometry)>();

                    void OfferNextIsobusTool()
                    {
                        if (vm.IsPromptPending) return;
                        while (toolOffers.TryDequeue(out var item))
                        {
                            var (offer, geometry) = item;
                            if (!connectedImplements.TryGetValue(offer.Name, out var current) || !ReferenceEquals(current, offer))
                                continue;
                            if (offer.HasSavedProfile(configService.ToolsDirectory, configService.GetAvailableToolProfiles()))
                                continue;
                            var vehicle = toolStore.ActiveVehicleProfileName;
                            var tool = toolStore.ActiveToolProfileName;
                            string NewProfileName()
                            {
                                var baseName = offer.ProfileBaseName;
                                var existing = configService.GetAvailableToolProfiles();
                                string candidate = baseName;
                                for (int suffix = 2; existing.Contains(candidate, StringComparer.OrdinalIgnoreCase); suffix++)
                                    candidate = FormattableString.Invariant($"{baseName} ({suffix})");
                                return candidate;
                            }
                            var profile = NewProfileName();
                            var culture = System.Globalization.CultureInfo.GetCultureInfo("pl-PL");
                            var text = new System.Text.StringBuilder();
                            text.AppendLine(culture, $"{offer.Name} · sekcje: {offer.Sections} · szerokość robocza: {Meters(offer.WidthMeters * 1000)}");
                            var lateralOffset = geometry?.LateralOffsetMeters();
                            var setup = geometry?.LongitudinalSetup();
                            if (geometry is null)
                                text.AppendLine(offer.WidthMeters.HasValue
                                    ? "Brak pasującego lokalnego DDOP. Szerokość robocza zostanie podzielona równo między sekcje."
                                    : "Brak pasującego lokalnego DDOP i szerokości roboczej. Zmieni się tylko liczba sekcji.");
                            else
                            {
                                foreach (var connector in geometry.References.Where(r => r.Type == 6))
                                    text.AppendLine(culture, $"Zaczep {connector.Label}: typ ISO {connector.Connector?.ToString(culture) ?? "—"}, X / Y: {Meters(connector.Xmm)} / {Meters(connector.Ymm)}, sworzeń X: {Meters(connector.ConnectorPivotXmm)}");
                                text.AppendLine(culture, $"Punkt obrotu X / Y: {Meters(geometry.Device?.RotationXmm)} / {Meters(geometry.Device?.RotationYmm)}");
                                text.AppendLine(culture, $"Przesunięcie belki X / Y / Z: {Meters(geometry.BoomXmm)} / {Meters(geometry.BoomYmm)} / {Meters(geometry.BoomZmm)}");
                                text.AppendLine("Sekcja · szerokość · przesunięcie X / Y / Z");
                                for (int i = 0; i < geometry.Sections.Length; i++)
                                {
                                    var s = geometry.Sections[i];
                                    text.AppendLine(culture, $"{i + 1} · {Meters(s.WidthMm)} · {Meters(s.Xmm)} / {Meters(s.Ymm)} / {Meters(s.Zmm)}");
                                }
                                if (lateralOffset.HasValue) text.AppendLine(culture, $"Przesunięcie boczne narzędzia do zapisania: {Meters(lateralOffset * 1000)}");
                                if (setup is { } geometrySetup)
                                {
                                    text.AppendLine(geometrySetup.Type switch
                                    {
                                        "front" => "Profil: maszyna zawieszona z przodu.",
                                        "rear" => "Profil: maszyna zawieszona z tyłu.",
                                        _ => "Profil: maszyna ciągana.",
                                    });
                                    if (geometrySetup.HitchToPivot is double hitchToPivot)
                                        text.AppendLine(culture, $"Do zapisania: zaczep → oś {Meters(hitchToPivot * 1000)}, oś → punkt pracy {Meters(geometrySetup.PivotToWorkingPoint * 1000)}.");
                                    else
                                        text.AppendLine(culture, $"Do zapisania: zaczep → punkt pracy {Meters(geometrySetup.WorkingPoint * 1000)}.");
                                }
                                else
                                    text.AppendLine("DDOP nie określa jednoznacznie położenia zaczepu i osi. Sprawdź odległości w nowym profilu przed pracą.");
                            }
                            text.Append(culture, $"Utworzyć i wybrać nowy profil „{profile}” na podstawie bieżącego profilu?");
                            vm.ShowConfirmationDialog("Skonfigurować maszynę z ISOBUS?",
                                text.ToString(), "Tak", "Nie", () =>
                                {
                                    if (!tcService.Status.IsAlive || !connectedImplements.TryGetValue(offer.Name, out var active) ||
                                        !ReferenceEquals(active, offer) || toolStore.ActiveVehicleProfileName != vehicle ||
                                        toolStore.ActiveToolProfileName != tool)
                                    {
                                        server.ShowToast("The ISOBUS machine or active profile changed");
                                        return;
                                    }
                                    if (vm.IsAutoSteerEngaged || vm.IsSectionMasterOn || vm.IsManualSectionMode)
                                    {
                                        vm.ShowErrorDialog("Profil ISOBUS nie został zapisany", "Wyłącz automatyczne prowadzenie i główne sterowanie sekcjami, a następnie potwierdź ponownie.");
                                        toolOffers.Enqueue(item);
                                        return;
                                    }
                                    toolStore.Tool.IsSectionsNotZones = true;
                                    toolStore.NumSections = offer.Sections;
                                    if (geometry is not null)
                                    {
                                        var widths = (double[])toolStore.Tool.SectionWidths.Clone();
                                        for (int i = 0; i < geometry.Sections.Length; i++)
                                            if (geometry.Sections[i].WidthMm is > 0 and <= 100000)
                                                widths[i] = geometry.Sections[i].WidthMm!.Value / 10.0;
                                        toolStore.Tool.SectionWidths = widths;
                                        if (lateralOffset.HasValue) toolStore.Tool.Offset = lateralOffset.Value;
                                        if (geometry.Connector?.Connector is >= 1 and <= 10 and int hitchType)
                                            toolStore.Tool.HitchType = hitchType;
                                        if (setup is { } newSetup)
                                        {
                                            toolStore.Tool.SetToolType(newSetup.Type);
                                            if (newSetup.HitchToPivot.HasValue)
                                            {
                                                toolStore.Tool.TrailingHitchLength = newSetup.HitchToPivot.Value;
                                                toolStore.Tool.TrailingToolToPivotLength = newSetup.PivotToWorkingPoint!.Value;
                                            }
                                            else toolStore.Tool.WorkingPointFromHitch = newSetup.WorkingPoint;
                                        }
                                    }
                                    else if (offer.WidthMeters is double width)
                                        toolStore.ApplyDefaultSectionWidth(width * 100 / offer.Sections);
                                    toolStore.Tool.Width = toolStore.ActualToolWidth;
                                    var created = NewProfileName();
                                    configService.SaveToolProfileAs(created);
                                    server.ShowToast($"Utworzono profil ISOBUS: {created}");
                                });
                            return;
                        }
                    }
                    static string Meters(double? mm) => mm is double value
                        ? (value / 1000).ToString("0.###", System.Globalization.CultureInfo.GetCultureInfo("pl-PL")) + " m"
                        : "—";

                    void OnIsobusToolMessage(object? sender, UdpDataReceivedEventArgs e)
                    {
                        if (e.PGN != AgOpenWeb.Models.PgnNumbers.HARDWARE_MESSAGE ||
                            !AgOpenWeb.Services.Isobus.IsobusImplementAnnouncement.TryReadMessage(e.Data, out var text))
                            return;
                        if (text.StartsWith("Implement lost: ", StringComparison.Ordinal))
                        {
                            dispatcher.Post(() => connectedImplements.Remove(text["Implement lost: ".Length..].Trim()));
                            return;
                        }
                        if (AgOpenWeb.Services.Isobus.IsobusImplementAnnouncement.Parse(text) is not { } announcement) return;
                        dispatcher.Post(() =>
                        {
                            if (connectedImplements.TryGetValue(announcement.Name, out var known) && known == announcement)
                                return;
                            connectedImplements[announcement.Name] = announcement;
                            _ = Task.Run(() =>
                            {
                                AgOpenWeb.Services.Isobus.IsobusToolGeometry? geometry = null;
                                try
                                {
                                    if (System.Net.IPAddress.IsLoopback(e.RemoteEndPoint.Address) ||
                                        tcUdp.GetLocalIpAddresses().Contains(e.RemoteEndPoint.Address.ToString()))
                                        geometry = vt?.ReadLocalToolGeometry(announcement);
                                }
                                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or EntryPointNotFoundException)
                                {
                                    // The announcement is still usable if a local DDOP cannot be read.
                                }
                                dispatcher.Post(() =>
                                {
                                    toolOffers.Enqueue((announcement, geometry));
                                    OfferNextIsobusTool();
                                });
                            });
                        });
                    }
                    tcUdp.DataReceived += OnIsobusToolMessage;
                    server.Stopped += () => tcUdp.DataReceived -= OnIsobusToolMessage;
                    if (vt is not null) VirtualTerminalRemote.Start(server, vt);

                    // Capture + save the aerial imagery covering a boundary in a
                    // CRASH-ISOLATED child process — SkiaSharp can hard-crash on a
                    // headless board and must never take the host down. On success,
                    // apply the background back on the UI thread. A drawn boundary gets
                    // it at once; any other gets it on request (#500).
                    void CaptureBoundaryImagery(System.Collections.Generic.IReadOnlyList<(double E, double N)> pts)
                    {
                        if (vm.GetBoundaryImageryBounds(pts) is not { } bb) return;
                        var startedIn = vm.ActiveField; // its result goes to this field only (#969)
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            var outPath = System.IO.Path.Combine(
                                System.IO.Path.GetTempPath(), "AgOpenWeb_SatCap",
                                "BackPic_" + System.Guid.NewGuid().ToString("N") + ".png");
                            var ok = await imageryCapture.TryCaptureAsync(
                                bb.mercMinX, bb.mercMaxX, bb.mercMinY, bb.mercMaxY, outPath);
                            dispatcher.Post(() =>
                            {
                                if (!ok) { server.ShowToast("No aerial imagery: no internet?"); return; }
                                if (vm.ApplyCapturedBackground(startedIn, outPath,
                                        bb.nwLat, bb.nwLon, bb.seLat, bb.seLon,
                                        bb.mercMinX, bb.mercMaxX, bb.mercMinY, bb.mercMaxY))
                                    server.ShowToast("Aerial imagery saved");
                            });
                        });
                    }

                    var commandStore = services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>();
                    server.CommandHandler = (cmd, arg) =>
                        dispatcher.Post(() =>
                        {
                            // Whatever a command writes to the store is held to the settings' rules
                            // (SettingRules, #1098): a value refused is said to the operator, and the
                            // setting keeps its value. config.set answers for its own (below).
                            using var sent = AgOpenWeb.Models.Configuration.SettingSource.Command(commandStore, cmd,
                                refused => vm.ReportFailure(string.Join(". ", refused.Select(r => r.Reason))));
                            // A feature switched off (VT, web cards, AgShare) takes no
                            // commands: its controls are gone, and an old page can't reach it.
                            if (!AgOpenWeb.Models.FeatureSwitches.Allows(cmd, arg, AgOpenWeb.Models.FeatureSwitches.Enabled)) return;
                            var inv = System.Globalization.CultureInfo.InvariantCulture;
                            // Starting a line or path turns contour off first, like AgOpenGPS's
                            // track / AB+ / draw / record / path Go buttons (#110).
                            if (vm.IsContourModeOn && cmd is "track.activate" or "track.aPlus" or "track.latLonHeading" or "track.latLonAB" or "track.latLonPivot" or "track.drawStraight"
                                    or "track.drawCurve" or "track.recordCurve" or "track.recordPivot" or "track.driveAB" or "recpath.play")
                                vm.ToggleContourModeCommand?.Execute(null);

                            // Sim ids that set a property or carry an arg (all Tier-1,
                            // hardware-safe) are handled directly; the rest map to a VM
                            // command below.
                            switch (cmd)
                            {
                                case "sim.toggleEnable":
                                    vm.IsSimulatorEnabled = !vm.IsSimulatorEnabled; return;
                                case "sim.toggle10x":
                                    vm.IsSimulatorSpeed10x = !vm.IsSimulatorSpeed10x; return;
                                case "sim.togglePanel": // show/hide the sim panel; persisted across runs
                                {
                                    var ps = services.GetRequiredService<IPersistentStateService>();
                                    ps.State.SimulatorPanelVisible = !ps.State.SimulatorPanelVisible;
                                    ps.Save();
                                    vm.IsSimulatorPanelVisible = ps.State.SimulatorPanelVisible;
                                    return;
                                }
                                case "sim.setSteer":
                                    if (FiniteNumber(arg, out var deg))
                                        vm.SimulatorSteerAngle = deg;
                                    return;
                                case "sim.setCoords":
                                    var parts = arg.Split(',');
                                    if (parts.Length == 2
                                        && FiniteNumber(parts[0], out var lat)
                                        && FiniteNumber(parts[1], out var lon))
                                        vm.SetSimulatorCoordinates(lat, lon);
                                    return;
                                case "section.toggleZone": // Tier-2 (gated); arg = zone 1..8 (#111)
                                    if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, inv, out var zi))
                                        vm.ToggleZone(zi);
                                    return;
                                case "fielddata.resetTrip": // Tier-1; the card's trip Reset (#321)
                                    vm.ResetTrip();
                                    return;
                                case "isobus.sectionControl": // Tier-2 (gated); toggle the implement's section control (#312)
                                    services.GetRequiredService<AgOpenWeb.Services.Interfaces.IIsobusTaskControllerService>()
                                        .ToggleSectionControl();
                                    return;
                                // VT card: the implement's soft keys, buttons and input fields. Each
                                // arg starts with the terminal ("0," to "3,"): one card per terminal.
                                // vt.key arg = "t,s|b,id,p|r|a": soft key or button, object id, press,
                                // release or abort; the terminal repeats a held key.
                                case "vt.key":
                                {
                                    var k = arg.Split(',');
                                    if (vt is not null && k.Length == 4
                                        && int.TryParse(k[0], System.Globalization.NumberStyles.Integer, inv, out var kt)
                                        && ushort.TryParse(k[2], System.Globalization.NumberStyles.Integer, inv, out var kid))
                                        vt.Key(kt, k[1] == "b", kid,
                                            k[3] == "p" ? VtKeyAction.Press : k[3] == "r" ? VtKeyAction.Release : VtKeyAction.Abort);
                                    return;
                                }
                                case "vt.select": // arg = "t,id"
                                {
                                    var k = arg.Split(',');
                                    if (vt is not null && k.Length == 2
                                        && int.TryParse(k[0], System.Globalization.NumberStyles.Integer, inv, out var st)
                                        && ushort.TryParse(k[1], System.Globalization.NumberStyles.Integer, inv, out var sid))
                                        vt.Select(st, sid);
                                    return;
                                }
                                case "vt.number": // arg = "t,id,raw" (number, bool 0/1, list index)
                                case "vt.string": // arg = "t,id,text"
                                {
                                    var c1 = arg.IndexOf(',');
                                    var c2 = c1 < 0 ? -1 : arg.IndexOf(',', c1 + 1);
                                    if (vt is null || c2 < 0
                                        || !int.TryParse(arg[..c1], System.Globalization.NumberStyles.Integer, inv, out var nt)
                                        || !ushort.TryParse(arg[(c1 + 1)..c2], System.Globalization.NumberStyles.Integer, inv, out var nid))
                                        return;
                                    if (cmd == "vt.string") vt.SetString(nt, nid, arg[(c2 + 1)..]);
                                    else if (uint.TryParse(arg[(c2 + 1)..], System.Globalization.NumberStyles.Integer, inv, out var raw))
                                        vt.SetNumber(nt, nid, raw);
                                    return;
                                }
                                case "vt.escape": // arg = "t"
                                    if (vt is not null && int.TryParse(arg, System.Globalization.NumberStyles.Integer, inv, out var et))
                                        vt.Escape(et);
                                    return;
                                case "vt.activate": // arg = "t,NAME": the implement's NAME, 16 hex digits
                                {
                                    var k = arg.Split(',');
                                    if (vt is not null && k.Length == 2
                                        && int.TryParse(k[0], System.Globalization.NumberStyles.Integer, inv, out var at)
                                        && ulong.TryParse(k[1], System.Globalization.NumberStyles.HexNumber, inv, out var wsName))
                                        vt.Activate(at, wsName);
                                    return;
                                }
                                case "vt.gateway": // arg = "host" or "host:port", then a tab and the name of a gateway picked from the list; "" turns the terminal off
                                {
                                    int tab = arg.IndexOf('\t');
                                    vt?.SetGateway(tab < 0 ? arg : arg[..tab], tab < 0 ? "" : arg[(tab + 1)..]);
                                    return;
                                }
                                case "vt.adapter": // arg = an slcan adapter's serial port on this device; "" back to the gateway
                                    vt?.SetAdapter(arg);
                                    return;
                                case "vt.ports": // look for serial ports and gateways again (the gear's lists)
                                    vt?.RefreshPorts();
                                    return;
                                case "vt.count": // arg = how many terminals, 1 to 4
                                    if (vt is not null && int.TryParse(arg, System.Globalization.NumberStyles.Integer, inv, out var vc))
                                        vt.SetCount(vc);
                                    return;
                                case "section.toggle": // Tier-2 (gated); cycle one section
                                    if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, inv, out var si)
                                        && vm.ToggleSectionCommand?.CanExecute(si) == true)
                                        vm.ToggleSectionCommand.Execute(si);
                                    return;
                                case "config.set": // config bridge (Phase 9a). arg = "key:value"
                                    var ci = arg.IndexOf(':');
                                    if (ci > 0
                                        && ApplyCheckedConfigSet(
                                            services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>(),
                                            configService, arg[..ci], arg[(ci + 1)..]) is { } setNote)
                                    {
                                        // Refused (or changed by the app): say why, and send the
                                        // settings again so the box shows what is kept.
                                        vm.ReportFailure(setNote);
                                        server.ResendConfig();
                                    }
                                    return;
                                case "display.capResolution": // web auto-quality: arg = min multiplier
                                    if (FiniteNumber(arg, out var capMult)) // (2.5 = Medium)
                                        vm.CapDisplayResolution(capMult); // only coarsens; idempotent
                                    return;
                                case "display.maxTexture": // arg = the web view's largest texture side (px)
                                    if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, inv, out var maxTex))
                                        services.GetRequiredService<AgOpenWeb.Services.Interfaces.ICoverageMapService>()
                                            .LimitDisplaySide(maxTex); // only tightens; regrids an open field
                                    return;
                                case "view.save": // web camera tilt+zoom (+ follow mode, #176) persisted host-side (issue #35).
                                {                 // arg = "pitch|zoom[|mode]" (pitch radians, zoom px/m, client mode). Tier-1.
                                    var vparts = arg.Split('|');
                                    if (vparts.Length is 2 or 3
                                        && FiniteNumber(vparts[0], out var vpitch)
                                        && FiniteNumber(vparts[1], out var vzoom))
                                    {
                                        var ps = services.GetRequiredService<IPersistentStateService>();
                                        ps.State.WebCameraPitch = vpitch;
                                        ps.State.WebCameraZoom = vzoom;
                                        // Client numbering (0 N, 1 H, 2 Free, 3 Map) differs from the
                                        // enum's (Map=2, Free=3): map explicitly. Free (a temporary
                                        // "I panned" state) is never saved.
                                        if (vparts.Length == 3 && int.TryParse(vparts[2], out var vmode))
                                        {
                                            AgOpenWeb.Models.CameraMode? cm = vmode switch
                                            {
                                                0 => AgOpenWeb.Models.CameraMode.NorthUp,
                                                1 => AgOpenWeb.Models.CameraMode.HeadingUp,
                                                3 => AgOpenWeb.Models.CameraMode.Map,
                                                _ => null,
                                            };
                                            if (cm is { } m) ps.State.CameraMode = m;
                                        }
                                        ps.Save();
                                    }
                                    return;
                                }
                                case "roll.zeroCalibrate": // Tools→Roll Correction "Zero Roll":
                                    // capture the current live roll as the new zero offset.
                                    // Mirrors RollCalibrationStepViewModel.ZeroRollCommand
                                    // (RollZero += LiveRoll; LiveRoll is already post-calibration
                                    // so the running offset accumulates correctly on repeat presses).
                                {
                                    var rollStore = services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>();
                                    var rollState = services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>();
                                    rollStore.Ahrs.RollZero += rollState.Vehicle.Roll;
                                    var cfg = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IConfigurationService>();
                                    cfg.SaveProfiles(rollStore.ActiveVehicleProfileName, rollStore.ActiveToolProfileName);
                                    return;
                                }
                                case "heading.resetDirection": // tap on the vehicle (AgOpenGPS "Reset Direction");
                                    // Tier-2: it changes the heading the steering uses.
                                    services.GetRequiredService<AgOpenWeb.Services.Interfaces.IGpsHeadingFusionService>().ResetDirection();
                                    return;
                                case "field.deleteApplied": // Tier-1; browser already confirmed
                                    vm.DeleteAppliedAreaConfirmed();
                                    return;
                                case "field.importTracks": // arg = source field name (Tier-1)
                                    if (vm.ImportTracksFromFieldCommand?.CanExecute(arg) == true)
                                        vm.ImportTracksFromFieldCommand.Execute(arg);
                                    return;
                                case "recpath.save": // arg = name typed in the browser (Tier-1)
                                    vm.RecordedPathName = arg;
                                    vm.SaveNamedRecordedPathCommand?.Execute(null);
                                    return;
                                case "recpath.selectFile": // arg = saved path name → load for playback (Tier-1)
                                    vm.SelectedRecFile = arg;
                                    return;
                                case "recpath.delete": // arg = saved path name (Tier-1; browser confirmed)
                                    if (vm.DeleteRecordedPathCommand?.CanExecute(arg) == true)
                                        vm.DeleteRecordedPathCommand.Execute(arg);
                                    return;
                                case "lists.refresh": // a list panel opened: the projector re-reads its lists (SceneProjector.OnCommand, #604)
                                    return;
                                case "import.scan": // a picker opened: list the Import folder, off the
                                    server.RequestImportScan(); // host thread (observers too: a read)
                                    return;
                                case "boundary.refresh": // rebuild the menu list from the field (Tier-1)
                                    vm.RefreshBoundaryList();
                                    return;
                                case "boundary.select": // arg = boundary list index (Tier-1)
                                    if (int.TryParse(arg, out var bsi)) vm.SelectedBoundaryIndex = bsi;
                                    return;
                                case "boundary.setOffset": // arg = recording offset cm (Tier-1)
                                    if (FiniteNumber(arg, out var boff)) vm.BoundaryOffset = boff;
                                    return;
                                case "boundary.toggleSectionControl": // ToggleButton has no command (Tier-1)
                                    vm.IsBoundarySectionControlOn = !vm.IsBoundarySectionControlOn;
                                    return;
                                case "track.rename": // Field Builder. arg = "index,new name". Ungated (field data, #111).
                                {
                                    var ri = arg.IndexOf(',');
                                    if (ri > 0 && int.TryParse(arg[..ri], out var rti))
                                        vm.RenameTrackAt(rti, arg[(ri + 1)..]);
                                    return;
                                }
                                case "track.aPlus": // Quick AB. arg = heading in degrees, or empty for
                                    // the vehicle's heading (#335). Ungated, like the other creators.
                                    vm.CreateAPlusLine(FiniteNumber(arg, out var apd) ? apd : null);
                                    return;
                                case "track.refSide": // Quick AB. arg = left|right: the side of a driven
                                    // line its first pass lies on; sent before A+ / Drive AB / Curve (#345)
                                    vm.TrackRefSideRight = arg != "left";
                                    return;
                                case "track.latLonHeading": // Quick AB. arg = "lat,lon,heading" (#335)
                                case "track.latLonAB":      // Quick AB. arg = "latA,lonA,latB,lonB" (#335)
                                case "track.latLonPivot":   // Quick AB. arg = "lat,lon" of a water pivot's centre
                                {
                                    var llParts = arg.Split(',');
                                    var ll = new double[llParts.Length];
                                    for (int i = 0; i < llParts.Length; i++)
                                        if (!FiniteNumber(llParts[i], out ll[i])) return;
                                    if (cmd == "track.latLonHeading" && ll.Length == 3)
                                        vm.CreateLatLonHeadingLine(ll[0], ll[1], ll[2]);
                                    else if (cmd == "track.latLonAB" && ll.Length == 4)
                                        vm.CreateLatLonABLine(ll[0], ll[1], ll[2], ll[3]);
                                    else if (cmd == "track.latLonPivot" && ll.Length == 2)
                                        vm.CreateLatLonPivot(ll[0], ll[1]);
                                    return;
                                }
                                case "track.select": // Tracks manager / Field Builder — tap a row:
                                {                    // that track becomes active (#148). arg = index.
                                    if (int.TryParse(arg, out var tsi)) vm.SelectTrackAt(tsi);
                                    return;
                                }
                                case "track.delete": // Tracks manager / Field Builder. arg = highlighted index (#109).
                                    vm.DeleteTrackAt(int.TryParse(arg, out var tdel) ? tdel : -1);
                                    return;
                                case "track.swapAB": // Tracks manager. arg = highlighted index (#109).
                                    vm.SwapTrackABAt(int.TryParse(arg, out var tswi) ? tswi : -1);
                                    return;
                                case "track.activate": // Tracks manager Activate (AgOpenGPS "Use"). arg = highlighted
                                    vm.ActivateTrackAt(int.TryParse(arg, out var tai) ? tai : -1); // index, or -1 (#109).
                                    return;
                                case "track.setVisible": // arg = "index,0|1" — show/hide on map.
                                {
                                    var vp = arg.Split(',');
                                    if (vp.Length == 2 && int.TryParse(vp[0], out var tvi)
                                        && tvi >= 0 && tvi < vm.SavedTracks.Count)
                                    {
                                        vm.SavedTracks[tvi].IsVisible = vp[1] == "1";
                                        vm.OnTrackVisibilityChanged();
                                    }
                                    return;
                                }
                                case "headland.fromMapPoints": // Field Builder stage 2. arg =
                                {                              // "<line|curve>,offset,e1,n1,e2,n2"
                                    var hp = arg.Split(',');   // (m). Host snaps to boundary +
                                    if (hp.Length >= 6         // builds the segment + headland.
                                        && FiniteNumber(hp[1], out var hoff)
                                        && FiniteNumber(hp[2], out var he1)
                                        && FiniteNumber(hp[3], out var hn1)
                                        && FiniteNumber(hp[4], out var he2)
                                        && FiniteNumber(hp[5], out var hn2))
                                        vm.RemoteCreateHeadlandFromMapPoints(
                                            hp[0] == "curve", hoff, he1, hn1, he2, hn2);
                                    return;
                                }
                                case "headland.wholeBoundary": // arg = offset (m). Whole boundary
                                    if (FiniteNumber(arg, out var hwb)) // offset inward.
                                        vm.RemoteCreateHeadlandWholeBoundary(hwb);
                                    return;
                                case "headland.setOffset": // arg = "index,offset" (m).
                                {
                                    var so = arg.Split(',');
                                    if (so.Length == 2 && int.TryParse(so[0], out var hsi)
                                        && FiniteNumber(so[1], out var hso))
                                        vm.RemoteSetHeadlandOffsetAt(hsi, hso);
                                    return;
                                }
                                case "headland.delete": // arg = segment index.
                                    if (int.TryParse(arg, out var hdi)) vm.RemoteDeleteHeadlandAt(hdi);
                                    return;
                                case "headland.deleteAll":
                                    vm.RemoteDeleteAllHeadland();
                                    return;
                                case "headland.undo": // the builder's last edit (#978)
                                    vm.RemoteUndoHeadland();
                                    return;
                                case "headland.rename": // arg = "index,new name" (name may contain commas)
                                {
                                    var hr = arg.IndexOf(',');
                                    if (hr > 0 && int.TryParse(arg[..hr], out var hri))
                                        vm.RemoteRenameHeadlandAt(hri, arg[(hr + 1)..]);
                                    return;
                                }
                                case "track.editSave": // stage 4 on-map edit. arg = "index;e,n;e,n;…"
                                {
                                    var teParts = arg.Split(';');
                                    if (teParts.Length >= 3 && int.TryParse(teParts[0], out var tei))
                                    {
                                        var ep = new System.Collections.Generic.List<(double, double)>();
                                        for (int k = 1; k < teParts.Length; k++)
                                        {
                                            var en = teParts[k].Split(',');
                                            if (en.Length == 2
                                                && FiniteNumber(en[0], out var pe)
                                                && FiniteNumber(en[1], out var pn))
                                                ep.Add((pe, pn));
                                        }
                                        if (ep.Count >= 2) vm.RemoteSaveTrackEdit(tei, ep);
                                    }
                                    return;
                                }
                                case "headland.editSave": // stage 4. arg = "index,e1,n1,e2,n2"
                                {
                                    var hp = arg.Split(',');
                                    if (hp.Length >= 5 && int.TryParse(hp[0], out var hei)
                                        && FiniteNumber(hp[1], out var he1)
                                        && FiniteNumber(hp[2], out var hn1)
                                        && FiniteNumber(hp[3], out var he2)
                                        && FiniteNumber(hp[4], out var hn2))
                                        vm.RemoteSaveHeadlandEdit(hei, he1, hn1, he2, hn2);
                                    return;
                                }
                                case "tram.add": // Field Builder Tram tab — add a system.
                                    vm.RemoteAddTramSystem();
                                    return;
                                case "tram.delete": // arg = system index.
                                    if (int.TryParse(arg, out var tdi)) vm.RemoteDeleteTramSystemAt(tdi);
                                    return;
                                case "tram.set": // arg = "index,field,value" (value may contain commas: track name)
                                {
                                    var t1 = arg.IndexOf(',');
                                    var t2 = t1 >= 0 ? arg.IndexOf(',', t1 + 1) : -1;
                                    if (t2 > t1 && int.TryParse(arg[..t1], out var tsi))
                                        vm.RemoteSetTramField(tsi, arg[(t1 + 1)..t2], arg[(t2 + 1)..]);
                                    return;
                                }
                                case "webcard.save":   // Web card bookmarks: "index\tname\turl", index −1 adds.
                                case "webcard.delete": // "index".
                                {
                                    var st = services.GetRequiredService<ISettingsService>();
                                    var wp = arg.Split('\t');
                                    var edited = !int.TryParse(wp[0], out var wi) ? null
                                        : cmd == "webcard.delete" ? AgOpenWeb.Models.WebCardBookmarks.Delete(st.Settings.WebCards, wi)
                                        : wp.Length == 3 ? AgOpenWeb.Models.WebCardBookmarks.Save(st.Settings.WebCards, wi, wp[1], wp[2])
                                        : null;
                                    if (edited is null) { server.ShowToast("Bookmark not saved: a name and an http:// or https:// address"); return; }
                                    st.Settings.WebCards = edited; // replaced whole: the broadcaster reads it
                                    st.Save();
                                    return;
                                }
                                case "boundary.importKmlFile": // Import-KML picker. arg = KML file name.
                                    vm.RemoteImportKmlBoundary(arg);
                                    return;
                                case "boundary.fromMapPoints": // Phase MT — Draw boundary on map.
                                case "boundary.obstacleFromMapPoints": // An obstacle drawn (#1082).
                                {                              // arg = "e,n;e,n;…" (field E/N from s2w).
                                    bool obstacle = cmd == "boundary.obstacleFromMapPoints";
                                    var bmp = new System.Collections.Generic.List<(double, double)>();
                                    foreach (var pair in arg.Split(';'))
                                    {
                                        var en = pair.Split(',');
                                        if (en.Length == 2
                                            && FiniteNumber(en[0], out var pe)
                                            && FiniteNumber(en[1], out var pn))
                                            bmp.Add((pe, pn));
                                    }
                                    vm.RemoteCreateBoundaryFromMapPoints(bmp, obstacle);
                                    // The aerial is the field's, for its outer boundary: an
                                    // obstacle leaves it as it is.
                                    if (!obstacle) CaptureBoundaryImagery(bmp);
                                    return;
                                }
                                case "boundary.captureImagery": // Boundary menu: the aerial for the
                                    if (vm.OuterBoundaryPoints() is { } obp) // field's boundary, however
                                        CaptureBoundaryImagery(obp);         // it was made (#500).
                                    else server.ShowToast("The field has no boundary");
                                    return;
                                case "track.drawPoint": // Phase MT — map-tap AB/curve point.
                                {                       // arg = "e,n" (m, from s2w). Routes to the
                                    var tp = arg.Split(','); // native SetABPointCommand (DrawAB =
                                    if (tp.Length >= 2  // tap A then B; DrawCurve = tap N points).
                                        && FiniteNumber(tp[0], out var te)
                                        && FiniteNumber(tp[1], out var tn))
                                    {
                                        var pos = new AgOpenWeb.Models.Position { Easting = te, Northing = tn };
                                        if (vm.SetABPointCommand?.CanExecute(pos) == true)
                                            vm.SetABPointCommand.Execute(pos);
                                    }
                                    return;
                                }
                                case "track.boundaryCurveSeg": // "Bnd. Curve": tap A + B on the boundary.
                                {                              // arg = "aE,aN,bE,bN[,viaE,viaN]" (m, from s2w):
                                    var bc = arg.Split(',');   // via = a point on the way round picked (#450)
                                    if (bc.Length >= 4
                                        && FiniteNumber(bc[0], out var caE)
                                        && FiniteNumber(bc[1], out var caN)
                                        && FiniteNumber(bc[2], out var cbE)
                                        && FiniteNumber(bc[3], out var cbN))
                                    {
                                        Models.Base.Vec2? via = bc.Length >= 6
                                            && FiniteNumber(bc[4], out var cvE)
                                            && FiniteNumber(bc[5], out var cvN)
                                            ? new Models.Base.Vec2(cvE, cvN) : null;
                                        vm.RemoteCreateBoundaryCurveSegment(caE, caN, cbE, cbN, via);
                                    }
                                    return;
                                }
                                case "flag.placeAt": // Phase MT map-tap. arg = "easting,northing"
                                {                     // (m, field-local, from s2w). Tier-1 marker.
                                    var fp = arg.Split(',');
                                    if (fp.Length >= 2
                                        && FiniteNumber(fp[0], out var fe)
                                        && FiniteNumber(fp[1], out var fn))
                                        vm.PlaceFlagAtWorldPosition(fe, fn);
                                    return;
                                }
                                // Flag list (Phase MT). Index into the projected flag list. Tier-1.
                                case "flag.delete":
                                    if (int.TryParse(arg, out var fdi)) vm.DeleteFlagAt(fdi);
                                    return;
                                case "track.deleteAll": // Field Builder; browser already confirmed (#109)
                                    vm.DeleteAllTracksConfirmed();
                                    return;
                                case "prompt.answer": // arg = "seq,yes(1|0),checkbox(1|0)" — answers the
                                {                     // host's pending confirm/error (#109). Gated.
                                    var pa = arg.Split(',');
                                    if (pa.Length == 3 && int.TryParse(pa[0], out var pseq))
                                    {
                                        vm.AnswerPrompt(pseq, pa[1] == "1", pa[2] == "1");
                                        OfferNextIsobusTool();
                                    }
                                    return;
                                }
                                case "flag.deleteAll":
                                    vm.DeleteAllFlagsRemote();
                                    return;
                                case "flag.rename": // arg = "index,new name" (name may contain commas)
                                {
                                    var fc = arg.IndexOf(',');
                                    if (fc > 0 && int.TryParse(arg[..fc], out var fri))
                                        vm.RenameFlagAt(fri, arg[(fc + 1)..]);
                                    return;
                                }
                                case "flag.setColor": // arg = "index,ColorName" (FlagColor enum)
                                {
                                    var sc = arg.Split(',');
                                    if (sc.Length == 2 && int.TryParse(sc[0], out var fsi)
                                        && Enum.TryParse<AgOpenWeb.Models.FlagColor>(sc[1], out var col))
                                        vm.SetFlagColorAt(fsi, col);
                                    return;
                                }
                                case "offset.set": // Offset Fix manual entry. arg = "easting,northing" (m)
                                {
                                    var op = arg.Split(',');
                                    if (op.Length == 2
                                        && FiniteNumber(op[0], out var oe)
                                        && FiniteNumber(op[1], out var on))
                                        vm.OffsetFixSet(oe, on);
                                    return;
                                }
                                case "profile.save": // persist active vehicle+tool profiles (Phase 9b)
                                    var cs = services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>();
                                    configService.SaveProfiles(cs.ActiveVehicleProfileName, cs.ActiveToolProfileName);
                                    return;
                                // --- Vehicle & Tool picker hub (Phase 9). Args are tab-separated. ---
                                case "profile.load": case "profile.new": case "profile.delete":
                                case "profile.rename": case "profile.reset":
                                case "profile.configureVehicle": case "profile.configureTool":
                                    if (AgOpenWeb.Services.Profile.ProfilePicker.Apply(
                                        services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>(),
                                        configService, cmd, arg) is { } profileNote)
                                        vm.ReportFailure(profileNote);
                                    return;
                                // --- AutoSteer config hardware-push actions (Phase 9). All
                                // route through the AutoSteerConfigViewModel so the PGN /
                                // MarkChanged / free-drive logic is shared with native, not
                                // duplicated. All "autosteer." → Tier-2 gated (push to module
                                // / motor actuation). Plain field edits ride config.set above.
                                case "autosteer.sendSave": case "autosteer.zeroWas":
                                case "autosteer.reset":
                                case "autosteer.freedrive.toggle": case "autosteer.freedrive.left":
                                case "autosteer.freedrive.right": case "autosteer.freedrive.center":
                                {
                                    vm.EnsureAutoSteerConfigViewModel();
                                    var asvm = vm.AutoSteerConfigViewModel!;
                                    System.Windows.Input.ICommand? ac = cmd switch
                                    {
                                        "autosteer.sendSave" => asvm.SendAndSaveCommand,
                                        "autosteer.zeroWas" => asvm.ZeroWasCommand,
                                        "autosteer.reset" => asvm.ConfirmResetCommand, // web shows its own confirm
                                        "autosteer.freedrive.toggle" => asvm.ToggleFreeDriveCommand,
                                        "autosteer.freedrive.left" => asvm.SteerLeftCommand,
                                        "autosteer.freedrive.right" => asvm.SteerRightCommand,
                                        "autosteer.freedrive.center" => asvm.SteerCenterCommand,
                                        _ => null,
                                    };
                                    if (ac?.CanExecute(null) == true) ac.Execute(null);
                                    return;
                                }
                                // --- Smart-WAS calibration dialog actions. Routed through
                                // SmartWasViewModel (shared WAS-offset/PGN/buffer logic).
                                // All "smartwas." → Tier-2 gated (calibrate while engaged). ---
                                case "smartwas.start": case "smartwas.stop":
                                case "smartwas.reset": case "smartwas.apply":
                                {
                                    vm.EnsureSmartWasViewModel();
                                    var sw = vm.SmartWasViewModel!;
                                    System.Windows.Input.ICommand? sc = cmd switch
                                    {
                                        "smartwas.start" => sw.StartCommand,
                                        "smartwas.stop" => sw.StopCommand,
                                        "smartwas.reset" => sw.ResetCommand,
                                        "smartwas.apply" => sw.ApplyCommand,
                                        _ => null,
                                    };
                                    if (sc?.CanExecute(null) == true) sc.Execute(null);
                                    return;
                                }
                                // --- Steer Wizard (host-driven). The real SteerWizardViewModel
                                // runs here; the browser forwards nav + edits + actions. Only
                                // wizard.action (calibration/actuation) is Tier-2 gated. ---
                                case "wizard.open":
                                    vm.StartRemoteSteerWizard();
                                    wizardActive = true;
                                    return;
                                case "wizard.cancel": case "wizard.close":
                                    vm.SteerWizardViewModel?.CancelCommand.Execute(null);
                                    vm.EndRemoteSteerWizard();
                                    wizardActive = false;
                                    return;
                                case "wizard.next": ExecCmd(vm.SteerWizardViewModel?.NextCommand); return;
                                case "wizard.back": ExecCmd(vm.SteerWizardViewModel?.BackCommand); return;
                                case "wizard.skip": ExecCmd(vm.SteerWizardViewModel?.SkipCommand); return;
                                case "wizard.finish":
                                    ExecCmd(vm.SteerWizardViewModel?.FinishCommand);
                                    vm.EndRemoteSteerWizard();
                                    wizardActive = false;
                                    return;
                                case "wizard.hw": // arg = hardware level 0/1/2
                                    SetWizardProp(services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>(),
                                        vm.SteerWizardViewModel, "HardwareLevel", arg);
                                    return;
                                case "wizard.set": // arg = "Property:value" on the current step
                                {
                                    var wi = arg.IndexOf(':');
                                    if (wi > 0 && SetWizardProp(services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>(),
                                            vm.SteerWizardViewModel, arg[..wi], arg[(wi + 1)..]) is { } wizardRefused)
                                        vm.ReportFailure(wizardRefused); // the field keeps its value
                                    return;
                                }
                                case "wizard.action": // arg = command base name on the current step
                                    InvokeWizardAction(vm.SteerWizardViewModel, arg);
                                    return;
                                // --- Network IO (Phase 9). Module scan (PGN 202) is a harmless
                                // probe (Tier-1); the subnet change (PGN 201) restarts every
                                // module, so it is gated (Tier-2). Both go straight to the UDP
                                // service — no PGN logic in JS. ---
                                case "net.scan":
                                    services.GetRequiredService<IUdpCommunicationService>().ScanModules();
                                    return;
                                case "net.subnet": // arg = "o1.o2.o3" (gated)
                                {
                                    var oct = arg.Split('.');
                                    if (oct.Length == 3
                                        && byte.TryParse(oct[0], out var o1)
                                        && byte.TryParse(oct[1], out var o2)
                                        && byte.TryParse(oct[2], out var o3))
                                        services.GetRequiredService<IUdpCommunicationService>().SetModuleSubnet(o1, o2, o3);
                                    return;
                                }
                                // --- NTRIP profile CRUD (Phase 9). Calls INtripProfileService
                                // directly (mirrors the vehicle/tool ApplyProfileCommand path);
                                // confirmations happen client-side. Tier-1 (config files). ---
                                case "ntrip.save": case "ntrip.delete": case "ntrip.setDefault":
                                case "ntrip.test": case "ntrip.switch": case "ntrip.mountpoints": case "ntrip.mountpoints.clear": case "ntrip.use":
                                    ApplyNtripCommand(
                                        services.GetRequiredService<INtripProfileService>(),
                                        services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>(),
                                        dispatcher, cmd, arg, vm, services.GetService<IGpsService>());
                                    return;
                                // --- Field Operations (Phase 9). Lifecycle routes through the real
                                // StartWorkSessionDialogViewModel (host-driven) so field/job open/
                                // start/resume/delete reuse MainViewModel's orchestration; deletes
                                // are confirmed client-side. Tier-1 (data management, not actuation). ---
                                case "field.openOnly": case "field.startJob": case "field.resumeJob":
                                case "field.deleteField": case "field.deleteJob": case "field.new":
                                case "field.fromExisting": case "field.fromIsoXml": case "field.fromKml":
                                    ApplyFieldCommand(vm, cmd, arg);
                                    return;
                                case "field.resumeLast": ExecCmd(vm.ResumeLastJobCommand); return;
                                case "field.driveIn": ExecCmd(vm.DriveInCommand); return;
                                case "field.driveInOpen": vm.DriveInOpen(arg); return; // pick-list choice (#109)
                                case "field.close": ExecCmd(vm.CloseFieldCommand); return;
                                // Unsaved-coverage guard resolution (the web prompt mirrors the
                                // host's DialogType.UnsavedCoverage). Save creates a job then
                                // finishes the close; Discard closes dropping coverage; Cancel
                                // abandons the close. Tier-1 (same as field.close).
                                case "coverage.saveJob": ExecCmd(vm.SaveCoverageToJobCommand); return;
                                case "coverage.discardClose": ExecCmd(vm.DiscardCoverageAndCloseCommand); return;
                                case "coverage.cancelClose": ExecCmd(vm.CancelUnsavedCoverageCommand); return;
                                // --- AgShare cloud sync (test / fetch / download / upload).
                                // Replicates the dialog code-behind orchestration host-side;
                                // results land in ApplicationState.AgShare. Tier-1. ---
                                case "agshare.test": case "agshare.fetch": case "agshare.download":
                                case "agshare.downloadAll": case "agshare.upload":
                                    AgShareRemote.Handle(cmd, arg,
                                        services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>(),
                                        services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>(),
                                        services.GetRequiredService<ISettingsService>());
                                    return;
                                // --- File / Application Menu (Phase 9). Language via the VM
                                // command; reset/hotkeys/bug-report via services/ConfigStore
                                // (reset confirmed client-side). Tier-1 (settings/data). ---
                                case "app.setLanguage":
                                    if (vm.SetLanguageCommand?.CanExecute(arg) == true) vm.SetLanguageCommand.Execute(arg);
                                    return;
                                case "app.resetSettings": case "app.setHotkey":
                                case "app.resetHotkeys": case "app.bugReport": case "app.bugReport.send":
                                    ApplyAppCommand(services, vm, cmd, arg, server.ClientDiagnosticsSummary);
                                    return;
                            }

                            System.Windows.Input.ICommand? c = cmd switch
                            {
                                "sim.steerLeft" => vm.SimulatorSteerLeftCommand,
                                "sim.steerRight" => vm.SimulatorSteerRightCommand,
                                "sim.speedUp" => vm.SimulatorSpeedUpCommand,
                                "sim.speedDown" => vm.SimulatorSpeedDownCommand,
                                "sim.stop" => vm.SimulatorStopCommand,
                                "sim.reset" => vm.ResetSimulatorCommand,
                                "sim.steerReset" => vm.ResetSteerAngleCommand,
                                "sim.reverseDir" => vm.SimulatorReverseDirectionCommand,
                                // Right-nav operational toolbar (Tier-2).
                                "contour.toggle" => vm.ToggleContourModeCommand,
                                "contour.lock" => vm.ToggleContourLockCommand, // #110
                                "section.master" => vm.ToggleSectionMasterCommand,
                                "section.manual" => vm.ToggleManualModeCommand,
                                "youturn.toggle" => vm.ToggleYouTurnCommand,
                                "youturn.direction" => vm.ToggleUTurnDirectionCommand,
                                "youturn.manualLeft" => vm.ManualYouTurnLeftCommand,
                                "youturn.manualRight" => vm.ManualYouTurnRightCommand,
                                "autosteer.toggle" => vm.ToggleAutoSteerCommand,
                                // Screen & Alerts (Phase 9): theme + display-quality cycle.
                                "display.toggleTheme" => vm.ToggleDayNightCommand,
                                "display.cycleResolution" => vm.CycleDisplayResolutionCommand,
                                // Bottom-nav field tools (Phase 8). track.* + headland.*
                                // are Tier-2 (guidance/section actuation, gated); the
                                // tool./map./flag./tram. ids are Tier-1 (display/markers).
                                "youturn.skipCycle" => vm.CycleUTurnSkipRowsCommand,
                                "youturn.skipToggle" => vm.ToggleUTurnSkipRowsCommand,
                                "headland.toggle" => vm.ToggleHeadlandCommand,
                                "headland.sectionToggle" => vm.ToggleSectionInHeadlandCommand,
                                "tram.cycle" => vm.ToggleTramDisplayCommand,
                                "tram.manualLeft" => vm.ToggleTramLeftManualCommand,  // tram lights (#451)
                                "tram.manualRight" => vm.ToggleTramRightManualCommand,
                                "tool.resetHeading" => vm.ResetToolHeadingCommand,
                                "map.cycleColor" => vm.ChangeMappingColorCommand,
                                "flag.placeHere" => vm.PlaceFlagHereCommand,
                                "track.snapLeft" => vm.SnapLeftCommand,
                                "track.snapRight" => vm.SnapRightCommand,
                                "track.snapPivot" => vm.SnapToPivotCommand,
                                "track.nudgeLeft" => vm.NudgeLeftCommand,
                                "track.nudgeRight" => vm.NudgeRightCommand,
                                "track.fineNudgeLeft" => vm.FineNudgeLeftCommand,
                                "track.fineNudgeRight" => vm.FineNudgeRightCommand,
                                "track.halfNudgeLeft" => vm.HalfToolNudgeLeftCommand,
                                "track.halfNudgeRight" => vm.HalfToolNudgeRightCommand,
                                "track.resetNudge" => vm.ResetNudgeCommand,
                                "track.refNudgeLeft" => vm.RefNudgeLeftCommand,    // Ref Nudge panel (#489)
                                "track.refNudgeRight" => vm.RefNudgeRightCommand,
                                "track.refHalfNudgeLeft" => vm.RefHalfNudgeLeftCommand,
                                "track.refHalfNudgeRight" => vm.RefHalfNudgeRightCommand,
                                "track.refNudgeBegin" => vm.RefNudgeBeginCommand,
                                "track.refNudgeSave" => vm.RefNudgeSaveCommand,
                                "track.refNudgeUndo" => vm.RefNudgeUndoCommand,
                                "track.extendA" => vm.ExtendTrackACommand,
                                "track.extendB" => vm.ExtendTrackBCommand,
                                "track.shrinkA" => vm.ShrinkTrackACommand,
                                "track.shrinkB" => vm.ShrinkTrackBCommand,
                                "track.cycle" => vm.CycleABLinesCommand,
                                "track.cycleBack" => vm.CycleABLinesBackCommand,
                                "track.smoothBegin" => vm.SmoothBeginCommand,   // Smooth Curve panel (#929)
                                "track.smoothMore" => vm.SmoothMoreCommand,
                                "track.smoothLess" => vm.SmoothLessCommand,
                                "track.smoothSave" => vm.SmoothSaveCommand,
                                "track.smoothCancel" => vm.SmoothCancelCommand,
                                "track.deleteContours" => vm.DeleteContoursCommand,
                                "track.autoTrack" => vm.ToggleAutoTrackCommand,
                                "track.createFromBoundary" => vm.CreateTrackFromBoundaryCommand,
                                // Phase MT — draw-on-map track creation (mirrors native
                                // DrawABDialog). The point taps ride track.drawPoint (arg
                                // switch above); these are the mode/lifecycle + boundary-
                                // based creators. All Tier-2 (track.* changes guidance).
                                "track.drawStraight" => vm.StartDrawABModeCommand,
                                "track.drawCurve" => vm.StartDrawCurveModeCommand,
                                "track.drawFinish" => vm.FinishDrawCurveCommand,
                                "track.drawUndo" => vm.UndoLastDrawnPointCommand,
                                "track.drawCancel" => vm.CancelABCreationCommand,
                                "track.boundaryCurve" => vm.CreateCurveFromBoundaryCommand,
                                "track.allEdges" => vm.CreateTracksFromAllEdgesCommand,

                                // Quick-AB selector (GPS-driven): drive A→B, record a curve
                                // by driving, and set-point-at-vehicle (param ignored in
                                // DriveAB/Curve modes → uses live GPS).
                                "track.driveAB" => vm.StartDriveABCommand,
                                "track.recordCurve" => vm.StartCurveRecordingCommand,
                                "track.recordPivot" => vm.StartPivotRecordingCommand,
                                "track.finishCurve" => vm.FinishCurveRecordingCommand,
                                "track.setABGps" => vm.SetABPointCommand,
                                // Tracks manager toolbar (act on the active/selected track).
                                "track.toggleRecPaths" => vm.ToggleRecordedPathsCommand,
                                // Field Tools — Recorded Path. Record/save/select are Tier-1
                                // (data); recpath.play drives the vehicle → Tier-2 (gated below).
                                "recpath.start" => vm.StartRecordedPathCommand,
                                "recpath.stop" => vm.StopRecordedPathCommand,
                                "recpath.play" => vm.PlayRecordedPathCommand,
                                "recpath.cycleResume" => vm.CycleResumeModeCommand,
                                "recpath.reverse" => vm.ReverseRecordedPathCommand,
                                "recpath.turnOff" => vm.TurnOffRecordedPathCommand,
                                // Field Tools — Boundary (Tier-1; geometry capture, not steering).
                                // Menu (operate on SelectedBoundaryIndex):
                                "boundary.delete" => vm.DeleteBoundaryCommand,
                                "boundary.driveThru" => vm.ToggleDriveThroughCommand,
                                "boundary.hard" => vm.ToggleHardCommand,
                                "boundary.importKml" => vm.ImportKmlBoundaryCommand,
                                "boundary.buildFromTracks" => vm.BuildFromTracksCommand,
                                "boundary.driveAround" => vm.DriveAroundFieldCommand,
                                "boundary.driveAroundInner" => vm.DriveAroundInnerBoundaryCommand,
                                // Player (drive-around recording):
                                "boundary.clear" => vm.ClearBoundaryCommand,
                                "boundary.undo" => vm.UndoBoundaryPointCommand,
                                "boundary.addPoint" => vm.AddBoundaryPointCommand,
                                "boundary.toggleLeftRight" => vm.ToggleBoundaryLeftRightCommand,
                                "boundary.toggleAntennaTool" => vm.ToggleBoundaryAntennaToolCommand,
                                "boundary.toggleRecording" => vm.ToggleRecordingCommand,
                                "boundary.stop" => vm.StopBoundaryRecordingCommand,
                                // Field Tools — Offset Fix D-pad (Tier-1; GPS drift nudge, 1 cm/click).
                                "offset.north" => vm.OffsetFixNorthCommand,
                                "offset.south" => vm.OffsetFixSouthCommand,
                                "offset.east" => vm.OffsetFixEastCommand,
                                "offset.west" => vm.OffsetFixWestCommand,
                                "offset.zero" => vm.OffsetFixZeroCommand,
                                _ => null, // unknown id → ignored (safety boundary)
                            };
                            if (c?.CanExecute(null) == true) c.Execute(null);
                        });

                    // Every command needs fresh control authority except the few an observer
                    // may send (#397: a second browser watches, it changes nothing).
                    server.IsRestrictedCommand = id => !ObserverIds.Contains(id);

                    // One operator, via the browser. When the control session ends —
                    // release, disconnect, or deadman — the machine must not keep
                    // actuating with no interface: disengage autosteer, turn sections
                    // off and close the steer wizard, which stops its motor test
                    // (MainViewModel.OnBrowserControlEnded). (Headless target → control
                    // state lives in the browser.)
                    // ControlAuthority raises Revoked just before Changed, on the same thread,
                    // so the failsafe's reason is here when the release below runs.
                    string? controlLostReason = null;
                    server.AuthorityChangedHandler = (held, name) =>
                    {
                        vt?.AbortKeys(); // a VT key held by the last holder ends here
                        if (held)
                        {
                            System.Diagnostics.Debug.WriteLine($"[remote] control taken by {name}");
                            // What the last loss of control switched off, told to the screen
                            // that has control now (the one that came back, or another).
                            dispatcher.Post(() =>
                            {
                                if (vm.TakeControlLostNotice() is { } notice) vm.ReportFailure(notice);
                            });
                            return;
                        }
                        bool involuntary = controlLostReason != null;
                        string offReason = "browser control ended: " + (controlLostReason ?? "released");
                        controlLostReason = null;
                        dispatcher.Post(() =>
                        {
                            vm.OnBrowserControlEnded(offReason, involuntary);
                            wizardActive = false;
                        });
                    };

                    // Involuntary loss (disconnect / deadman) — log the reason; the
                    // disengage runs in AuthorityChangedHandler (covers release too).
                    server.FailsafeHandler = reason =>
                    {
                        controlLostReason = reason;
                        System.Diagnostics.Debug.WriteLine($"[remote] actuation failsafe: {reason}");
                    };

                    // Steer Wizard projector: while the remote wizard is open, project the
                    // live SteerWizardViewModel to a WizardDto each broadcast tick; once the host
                    // has closed it under the screens (control lost), the closed frame. Read off
                    // the broadcaster thread (read-only; tolerates the same transient races
                    // as the other projectors).
                    server.WizardProvider = () =>
                        wizardActive && vm.SteerWizardViewModel is { } w ? BuildWizardDto(w)
                        : vm.SteerWizardClosedByHost ? AgOpenWeb.RemoteServer.WizardDto.ClosedByHost
                        : null;

                    // Pending confirm/error projector (#109): the host's ShowConfirmationDialog /
                    // ShowErrorDialog used to open a native overlay the web never saw, so the
                    // action waited forever (or the error was invisible). The browser holding
                    // control answers via prompt.answer. Read-only on the broadcaster thread.
                    server.PromptProvider = () =>
                    {
                        if (!vm.IsPromptPending) return AgOpenWeb.RemoteServer.PromptDto.None;
                        bool isError = vm.State.UI.ActiveDialog == AgOpenWeb.Models.State.DialogType.Error;
                        return isError
                            ? new AgOpenWeb.RemoteServer.PromptDto(vm.PromptSeq, 2,
                                vm.ErrorDialogTitle ?? "", vm.ErrorDialogMessage ?? "", "", "", "", false)
                            : new AgOpenWeb.RemoteServer.PromptDto(vm.PromptSeq, 1,
                                vm.ConfirmationDialogTitle ?? "", vm.ConfirmationDialogMessage ?? "",
                                vm.ConfirmationDialogConfirmLabel ?? "", vm.ConfirmationDialogCancelLabel ?? "",
                                vm.ConfirmationDialogCheckboxLabel ?? "", vm.ConfirmationDialogCheckboxChecked);
                    };

                    // Refusals and failures (#109): shown as a short notification on the web.
                    vm.FailureReported += msg => server.ShowToast(msg);
                    // A file's settings the store refused (a profile, appsettings.json): told once,
                    // to the first screen when none is connected yet (#1098).
                    services.GetRequiredService<AgOpenWeb.Services.SettingRefusalReporter>().Tell(server.ShowToastOrHold);
                    vm.NtripNoticeReported += msg => server.ShowToast(msg);

                    // AiO board messages (PGN 221), when "AiO Board Msgs" is on (#110).
                    if (services.GetService<IAutoSteerService>() is { } hwSteer)
                    {
                        var hwStore = services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>();
                        hwSteer.HardwareMessageReceived += (text, secs, warn) =>
                        {
                            if (hwStore.Display.HardwareMessagesEnabled) server.ShowHardwareMessage(text, secs, warn);
                        };
                    }

                    // Drive In found 2+ nearby fields (#109): offer them as a pick list.
                    vm.DriveInPickRequested += nearby => server.ShowDrivePick(nearby
                        .Select(f => new AgOpenWeb.RemoteServer.FieldEntryDto(
                            f.Name, true, f.DistanceKm, f.BoundaryAreaHectares))
                        .ToList());

                    // Recorded Path projector: the panel's UI state (IsRecordingPath,
                    // HasUnsaved, info/label) is VM-owned, so project it from the live VM
                    // each tick; the saved-path names come off disk (cached until it changes). Read-only on the
                    // broadcaster thread, same race tolerance as the other projectors.
                    server.RecordedPathProvider = () =>
                    {
                        var dir = services.GetRequiredService<AgOpenWeb.Services.IFieldService>()
                            .ActiveField?.DirectoryPath;
                        var recFiles = !string.IsNullOrEmpty(dir)
                            ? AgOpenWeb.Services.GeoJson.GeoJsonFieldService.ListRecordedPaths(dir)
                            : new System.Collections.Generic.List<string>();
                        var st = services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>();
                        var live = vm.LiveRecordingPoints;
                        var pts = new System.Collections.Generic.List<double>(live.Count * 2);
                        foreach (var p in live) { pts.Add(p.Easting); pts.Add(p.Northing); }
                        return new AgOpenWeb.RemoteServer.RecordedPathDto(
                            recFiles,
                            vm.IsRecordingPath,
                            st.RecordedPath.IsDrivingRecordedPath,
                            vm.HasUnsavedRecordedPath,
                            vm.RecordedPathInfo ?? "",
                            vm.ResumeModeLabel ?? "Start",
                            vm.RecordedPathName ?? "",
                            pts);
                    };

                    // Boundary projector: the menu list (VM BoundaryItems) + live
                    // drive-around recording metrics/points (IBoundaryRecordingService is
                    // the SoT) + the VM-owned record toggles. Read-only on the broadcaster
                    // thread, same race tolerance as the other projectors.
                    server.BoundaryProvider = () =>
                    {
                        var bst = services.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>();
                        var brs = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IBoundaryRecordingService>();
                        var items = new System.Collections.Generic.List<AgOpenWeb.RemoteServer.BoundaryItemDto>();
                        foreach (var it in vm.BoundaryItems)
                            items.Add(new AgOpenWeb.RemoteServer.BoundaryItemDto(
                                it.Index, it.BoundaryType, it.AreaHectares, it.IsDriveThrough, it.IsHard));
                        var bpts = new System.Collections.Generic.List<double>(brs.RecordedPoints.Count * 2);
                        foreach (var p in brs.RecordedPoints) { bpts.Add(p.Easting); bpts.Add(p.Northing); }
                        return new AgOpenWeb.RemoteServer.BoundaryDto(
                            items,
                            vm.SelectedBoundaryIndex,
                            vm.IsBoundaryPlayerPanelVisible,
                            brs.IsRecording,
                            bst.BoundaryRec.IsPaused,
                            brs.PointCount,
                            brs.AreaHectares,
                            vm.BoundaryOffset,
                            vm.IsDrawRightSide,
                            vm.IsDrawAtPivot,
                            vm.IsBoundarySectionControlOn,
                            bpts,
                            vm.IsRecordingObstacle);
                    };

                    // Web-camera view seed: the last tilt+zoom the client sent
                    // (view.save), persisted in appstate.json. Sent once per connection
                    // so any client restores the same view (issue #35).
                    server.ViewPrefsProvider = () =>
                    {
                        var st = services.GetRequiredService<IPersistentStateService>().State;
                        int webMode = st.CameraMode switch
                        {
                            AgOpenWeb.Models.CameraMode.NorthUp => 0,
                            AgOpenWeb.Models.CameraMode.HeadingUp => 1,
                            _ => 3, // Map; Free is never restored (#176)
                        };
                        return (st.WebCameraPitch, st.WebCameraZoom, webMode);
                    };

                    // Field Builder Headland-tab list: the segments live on the VM
                    // (MainViewModel.HeadlandSegments — no ApplicationState SoT), so project
                    // them from the live VM each tick. Read-only on the broadcaster thread,
                    // same transient-race tolerance as the other VM-coupled projectors.
                    // Heading chart (#111): like AgOpenGPS FormGraphHeading, GPS fix-to-fix vs
                    // IMU-corrected heading, straight from the heading stage.
                    var headingFusion = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IGpsHeadingFusionService>();
                    server.HeadingChartProvider = () => (headingFusion.GpsHeadingDeg, headingFusion.ImuCorrectedDeg);

                    // Field data card (#321): boundary area, actual area and the trip counters.
                    var fieldDataCoverage = services.GetRequiredService<AgOpenWeb.Services.Interfaces.ICoverageMapService>();
                    server.FieldDataProvider = () => vm.IsFieldOpen
                        ? new AgOpenWeb.RemoteServer.FieldDataDto(vm.FieldBoundaryAreaSqM,
                            fieldDataCoverage.ActualAreaCovered, fieldDataCoverage.TotalWorkedAreaUser, vm.TripDistanceMeters)
                        : null;

                    // ISOBUS task controller (#312): its heartbeat for the status frame.
                    var isobusSvc = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IIsobusTaskControllerService>();
                    server.IsobusProvider = () =>
                    {
                        var st = isobusSvc.Status;
                        return st.IsAlive
                            ? new AgOpenWeb.RemoteServer.IsobusDto(st.SectionControlEnabled, st.SectionCount, st.ClientCount, st.ReportedSections)
                            : null;
                    };

                    // GPS source (#157): the incoming sentence for the GPS detail card, and
                    // "Dual GPS on but no dual heading" while real GPS is live ($PANDA with
                    // Dual on: the heading stage falls back to the single-antenna heading).
                    var gpsSvc = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IGpsService>();
                    var steerForLabel = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IAutoSteerService>();
                    server.GpsSourceProvider = () =>
                    {
                        var sentence = gpsSvc.CurrentData?.SentenceType switch
                        {
                            AgOpenWeb.Models.GpsSentenceType.Panda => "PANDA",
                            AgOpenWeb.Models.GpsSentenceType.Paogi => "PAOGI",
                            AgOpenWeb.Models.GpsSentenceType.Ksxt => "KSXT",
                            // The family as the receiver prints it ("GGA+VTG+HPR"), once learned.
                            AgOpenWeb.Models.GpsSentenceType.NmeaEpoch =>
                                steerForLabel.GpsEpochs.IsLearned ? steerForLabel.GpsEpochs.FamilyText : "GGA…",
                            AgOpenWeb.Models.GpsSentenceType.Inspvax => "INSPVAX",
                            AgOpenWeb.Models.GpsSentenceType.Simulator => "SIM",
                            _ => "",
                        };
                        return (sentence, headingFusion.IsDualHeadingWarning && gpsSvc.IsGpsLive);
                    };

                    // System Data card (Network IO → GPS): like AgIO's and AgOpenGPS's
                    // "System Data" forms — attitude, each heading source before fusion,
                    // the sentence rate and the module's latest raw sentences.
                    var steerSvc = services.GetRequiredService<AgOpenWeb.Services.Interfaces.IAutoSteerService>();
                    // The data quality sensors, as judged in the last second.
                    server.DataQualityProvider = () =>
                    {
                        var streams = vm.DataQuality;
                        if (streams.Count == 0) return null;
                        var list = new AgOpenWeb.RemoteServer.DataStreamDto[streams.Count];
                        for (int i = 0; i < list.Length; i++)
                        {
                            var q = streams[i];
                            list[i] = new AgOpenWeb.RemoteServer.DataStreamDto(q.Name, (int)q.Finding, q.Faulty, q.RateHz, q.NominalHz, q.Amount);
                        }
                        return list;
                    };
                    // The control loop's delivered rate against the rate it asks for, and its
                    // worst gap in the last second: the dev overlay's TICK readout, and the same
                    // numbers in the bug report dump. A host whose timer cannot keep the 10 ms
                    // period (Windows at 15.6 ms: ~65 Hz for a requested 100) is why a section
                    // delay set to 2 s takes ~3 s there.
                    var controlLoopSvc = services.GetService<AgOpenWeb.Services.Interfaces.ISteerMachineLoopService>();
                    if (controlLoopSvc is not null)
                    {
                        server.ControlLoopProvider = () =>
                            (controlLoopSvc.MeasuredHz, controlLoopSvc.FrequencyHz, controlLoopSvc.WorstTickMs,
                             controlLoopSvc.IsStalled);
                    }
                    server.SystemDataProvider = () =>
                    {
                        var d = gpsSvc.CurrentData;
                        if (d == null) return null;
                        var raw = steerSvc.GpsSentences.GetSnapshot();
                        var sentences = new System.Collections.Generic.List<AgOpenWeb.RemoteServer.GpsSentenceDto>(raw.Sentences.Count);
                        foreach (var s in raw.Sentences)
                            sentences.Add(new AgOpenWeb.RemoteServer.GpsSentenceDto(s.Type, s.Text, s.AgeSeconds));
                        // Where the sentences come in: the sender's address and the port
                        // (the module port, or Ace's GPS1 / GPS2 ports a bridge may use).
                        var gpsAddress = services.GetRequiredService<IUdpCommunicationService>()
                            .GetModuleIpAddress(AgOpenWeb.Services.Interfaces.ModuleType.GPS) ?? "";
                        var port = steerSvc.LastGpsSource switch
                        {
                            AgOpenWeb.Models.GPS.GpsSource.Gps1 => "GPS1 :2211",
                            AgOpenWeb.Models.GPS.GpsSource.Gps2 => "GPS2 :2222",
                            _ => ":9999",
                        };
                        var source = gpsAddress.Length > 0 ? gpsAddress + " · " + port : "";
                        return new AgOpenWeb.RemoteServer.SystemDataDto(
                            d.ImuPitch, d.ImuYawRate,
                            d.ImuValid ? d.ImuHeading : double.NaN,
                            // The simulator's heading is flagged dual so the fusion takes it as is;
                            // it isn't an antenna reading.
                            d.HasDualHeading && d.SentenceType != AgOpenWeb.Models.GpsSentenceType.Simulator
                                ? d.CurrentPosition.Heading : double.NaN,
                            headingFusion.GpsHeadingDeg,
                            raw.RateHz, raw.Missed, raw.Rejected, sentences,
                            raw.BadChecksum, raw.UnknownSentence,
                            steerSvc.GpsLines.JoinedLines, steerSvc.GpsLines.DroppedBytes, source,
                            steerSvc.GpsEpochs.IncompleteEpochs);
                    };

                    server.HeadlandCanUndoProvider = () => vm.CanUndoHeadland; // #978
                    server.HeadlandSegsProvider = () =>
                    {
                        var segs = vm.HeadlandSegments;
                        var list = new System.Collections.Generic.List<AgOpenWeb.RemoteServer.HeadlandSegInfoDto>(segs.Count);
                        for (int i = 0; i < segs.Count; i++)
                        {
                            var s = segs[i];
                            var edit = vm.GetHeadlandSegmentEditLine(s);
                            var editPts = new System.Collections.Generic.List<AgOpenWeb.RemoteServer.Vec2Dto>(edit.Count);
                            foreach (var p in edit) editPts.Add(new AgOpenWeb.RemoteServer.Vec2Dto(p.Easting, p.Northing));
                            var bp = s.BoundaryPoints;
                            var endA = bp.Count > 0 ? new AgOpenWeb.RemoteServer.Vec2Dto(bp[0].Easting, bp[0].Northing) : new AgOpenWeb.RemoteServer.Vec2Dto(0, 0);
                            var endB = bp.Count > 0 ? new AgOpenWeb.RemoteServer.Vec2Dto(bp[^1].Easting, bp[^1].Northing) : new AgOpenWeb.RemoteServer.Vec2Dto(0, 0);
                            list.Add(new AgOpenWeb.RemoteServer.HeadlandSegInfoDto(
                                i, s.Name, s.Type.ToString(), s.Offset, s.IsEffective, editPts, endA, endB));
                        }
                        return list;
                    };

                    // Tram lines: the generated geometry lives in ITramLineService (pipeline
                    // state, not injected into the projector), so project it here. Native draws
                    // FOUR collections (SetTramLines): the outer + inner boundary tracks, the
                    // parallel lines, and the boundary-extra passes — gather them all.
                    var tramSvc = services.GetRequiredService<AgOpenWeb.Services.Interfaces.ITramLineService>();
                    server.TramLinesProvider = () =>
                    {
                        var outLines = new System.Collections.Generic.List<System.Collections.Generic.IReadOnlyList<AgOpenWeb.RemoteServer.Vec2Dto>>();
                        void Add(System.Collections.Generic.IReadOnlyList<AgOpenWeb.Models.Base.Vec2> line)
                        {
                            if (line == null || line.Count < 2) return;
                            var pl = new System.Collections.Generic.List<AgOpenWeb.RemoteServer.Vec2Dto>(line.Count);
                            foreach (var p in line) pl.Add(new AgOpenWeb.RemoteServer.Vec2Dto(p.Easting, p.Northing));
                            outLines.Add(pl);
                        }
                        // Display mode (#111): All, Lines only (parallel) or Outer only
                        // (boundary tracks) — AgOpenGPS tram.displayMode. Off is gated client-side.
                        var mode = services.GetRequiredService<AgOpenWeb.Models.Configuration.ConfigurationStore>().Tram.DisplayMode;
                        bool bnd = mode != AgOpenWeb.Models.Configuration.TramDisplayMode.LinesOnly;
                        bool par = mode != AgOpenWeb.Models.Configuration.TramDisplayMode.OuterOnly;
                        if (bnd)
                        {
                            Add(tramSvc.OuterBoundaryTrack);
                            Add(tramSvc.InnerBoundaryTrack);
                            foreach (var line in tramSvc.BoundaryExtraLines) Add(line);
                        }
                        if (par) foreach (var line in tramSvc.ParallelTramLines) Add(line);
                        return outLines;
                    };
    }
}
