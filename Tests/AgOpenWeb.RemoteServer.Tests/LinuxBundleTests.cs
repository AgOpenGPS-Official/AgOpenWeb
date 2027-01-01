// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The Linux bundles (#1288): one bundle per architecture, the launcher by default and the service by a
/// switch, and a bundle of its own for a Pi with the AOW HAT, built headless only. What the scripts stage
/// is read from them; what the installer does with its switch is run.
/// </summary>
[TestFixture]
public class LinuxBundleTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(path).ToArray()));

    private static (int Exit, string Out) Bash(string dir, params string[] args)
    {
        var start = new ProcessStartInfo("bash") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text);
    }

    [Test]
    public void There_is_one_Linux_package_script_and_it_stages_both_ways_to_run_the_app()
    {
        string linux = Path.Combine(RepoRoot(), "deploy", "linux");
        Assert.That(Directory.Exists(Path.Combine(linux, "launcher")), Is.False, "the launcher's bundle is the Linux bundle");
        string script = Read("deploy", "linux", "package.sh");
        // The bundle a simple user gets: run.sh and install.sh are the launcher's; the service's installer
        // and its unit are beside them.
        foreach (string file in new[] { "run.sh", "install.sh", "AgOpenWeb.desktop", "install-service.sh", "uninstall-service.sh", "agopenweb.service", "README.md" })
        {
            Assert.That(File.Exists(Path.Combine(linux, file)), Is.True, file);
            Assert.That(script, Does.Contain($"\"$SCRIPT_DIR/{file}\""), file + " is staged");
        }
        Assert.That(script, Does.Contain("NAME=\"agopenweb-$RID\""), "the name the update harness and the HAT repo knew the daemon bundle by");
    }

    [Test]
    public void The_debug_symbols_stay_in_the_bundles()
    {
        // A service's crash in the log names the file and the line only with them.
        Assert.That(Read("deploy", "linux", "package.sh"), Does.Not.Contain("-delete"));
        // Windows drops one: SkiaSharp's native symbols, a third of the zip, which .NET never reads.
        string windows = Read("deploy", "windows", "package.sh");
        Assert.That(windows, Does.Contain("find \"$STAGE\" -name 'libSkiaSharp*.pdb' -delete"));
        Assert.That(windows, Does.Not.Contain("-name '*.pdb'"), "the app's own stay");
    }

    [Test]
    public void The_installer_installs_the_launcher_and_hands_over_to_the_service_installer_on_its_switch()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("a bash script");
        string dir = Path.Combine(Path.GetTempPath(), "aow-bundle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "app"));
        try
        {
            File.Copy(Path.Combine(RepoRoot(), "deploy", "linux", "install.sh"), Path.Combine(dir, "install.sh"));
            File.Copy(Path.Combine(RepoRoot(), "deploy", "linux", "run.sh"), Path.Combine(dir, "run.sh"));
            File.Copy(Path.Combine(RepoRoot(), "deploy", "linux", "AgOpenWeb.desktop"), Path.Combine(dir, "AgOpenWeb.desktop"));
            File.WriteAllText(Path.Combine(dir, "app", "AgOpenWeb.Desktop"), "");
            // In place of the service's installer (root, /opt, systemd): one that says what it was given.
            File.WriteAllText(Path.Combine(dir, "install-service.sh"), "#!/usr/bin/env bash\necho \"service installer: $*\"\n");
            Bash(dir, "-c", "chmod +x install-service.sh");

            var service = Bash(dir, "install.sh", "--service", "--from", "app");
            Assert.That(service.Exit, Is.Zero, service.Out);
            Assert.That(service.Out.Trim(), Is.EqualTo("service installer: --from app"));

            // With no switch: the launcher, for this user, with its menu entry. Nothing of the service.
            string prefix = Path.Combine(dir, "installed"), home = Path.Combine(dir, "home");
            Directory.CreateDirectory(home);
            var launcher = Bash(dir, "-c", $"HOME='{home}' bash install.sh --prefix '{prefix}'");
            Assert.That(launcher.Exit, Is.Zero, launcher.Out);
            Assert.That(launcher.Out, Does.Not.Contain("service installer"));
            Assert.That(File.Exists(Path.Combine(prefix, "run.sh")), Is.True);
            Assert.That(File.Exists(Path.Combine(prefix, "app", "AgOpenWeb.Desktop")), Is.True);
            string entry = File.ReadAllText(Path.Combine(home, ".local", "share", "applications", "AgOpenWeb.desktop"));
            Assert.That(entry, Does.Contain("Exec=" + Path.Combine(prefix, "run.sh")));
            Assert.That(File.ReadAllText(Path.Combine(prefix, "run.sh")), Does.Contain("--launcher"), "a bare Linux exe starts headless");

            var wrong = Bash(dir, "install.sh", "--from", "app");
            Assert.That(wrong.Exit, Is.Not.Zero, "the service's options without --service are refused, not taken for the launcher's");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void The_HAT_bundle_is_the_services_alone_in_the_layout_the_HATs_installer_reads()
    {
        string script = Read("deploy", "linux", "package.sh");
        Assert.That(script, Does.Contain("NAME=\"agopenweb-hat-$RID\""));
        Assert.That(script, Does.Contain("-p:AgOpenWebTarget=Hat"));
        // install.sh there is the service's installer (the HAT's installer runs "install.sh --from app").
        Assert.That(script, Does.Contain("cp \"$SCRIPT_DIR/install-service.sh\" \"$STAGE/install.sh\""));
        Assert.That(script, Does.Contain("cp \"$SCRIPT_DIR/uninstall-service.sh\" \"$STAGE/uninstall.sh\""));
        Assert.That(script, Does.Contain("cp \"$SCRIPT_DIR/hat/appsettings.seed.json\" \"$STAGE/\""));
    }

    [Test]
    public void The_HAT_build_leaves_the_launcher_out_and_is_always_headless()
    {
        string project = Read("Platforms", "AgOpenWeb.Desktop", "AgOpenWeb.Desktop.csproj");
        Assert.That(project, Does.Contain("<PackageReference Include=\"Photino.NET\" Version=\"4.0.16\" Condition=\"'$(AgOpenWebTarget)' != 'Hat'\" />"));
        Assert.That(project, Does.Contain("<Compile Remove=\"Launcher\\**\" />"));
        string program = Read("Platforms", "AgOpenWeb.Desktop", "Program.cs");
        int hat = program.IndexOf("#if AGOPENWEB_HAT", StringComparison.Ordinal), other = program.IndexOf("#else", StringComparison.Ordinal);
        Assert.That(hat, Is.GreaterThan(0));
        string hatPart = program[hat..other];
        Assert.That(hatPart, Does.Contain("HeadlessHost.RunAsync(args)"));
        Assert.That(hatPart, Does.Not.Contain("Launcher"));
        // The switch is the Desktop shell's alone: no other project knows of it.
        foreach (string file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Shared"), "*.cs*", SearchOption.AllDirectories))
            if (!file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                Assert.That(File.ReadAllText(file), Does.Not.Contain("AGOPENWEB_HAT").And.Not.Contain("AgOpenWebTarget"), file);
    }

    [Test]
    public void The_seeded_settings_are_for_a_first_install_only_and_read_as_the_apps_settings()
    {
        string installer = Read("deploy", "linux", "install-service.sh");
        Assert.That(installer, Does.Contain("if [[ -f \"$SEED\" && ! -e \"$STATE_DIR/AgOpenWeb/appsettings.json\" ]]; then"),
            "never over settings the unit has");
        // The seed is a settings file as the app reads one: what it does not name keeps the app's default.
        string seed = Read("deploy", "linux", "hat", "appsettings.seed.json");
        string dir = Path.Combine(Path.GetTempPath(), "aow-seed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "appsettings.json"), seed);
            var settings = new AgOpenWeb.Services.SettingsService(dir);
            Assert.That(settings.Load(), Is.True, "the seed loads");
            Assert.That(settings.LastLoadStatus, Is.EqualTo(AgOpenWeb.Services.Storage.LoadOutcome.Ok));
        }
        finally { Directory.Delete(dir, true); }
    }
}
