// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.BugReport;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A bug report names the app's version and build, the ones About shows. It read them from its own library's assembly,
/// which is 1.0.0 in every build: every report and every issue it opened said "App Version: 1.0.0.0" and
/// "Build Info: 1.0.0+&lt;commit&gt;", whatever version of the app made it. The tests load a stand-in for the desktop
/// head (an assembly of that name carrying the app's version), as the app has its head loaded.
/// </summary>
[TestFixture, NonParallelizable]
public class BugReportAppVersionTests
{
    private const string AppInfo = "26.8.1+9e92e46";
    private string _dir = null!;
    private Assembly _head = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "appversion_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _head = Head("AgOpenWeb.Desktop", AppInfo);
    }

    [TearDown]
    public void TearDown()
    {
        GC.KeepAlive(_head);
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Test]
    public void The_reports_system_info_names_the_apps_version_and_build()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings());
        var zip = DebugDumpService.CreateDump(settings, RuntimeStateCapture.From(new ApplicationState()), new ConfigurationStore(),
            outputDirectory: _dir);

        string[] lines;
        using (var a = ZipFile.OpenRead(zip))
        using (var r = new StreamReader(a.GetEntry("system_info.txt")!.Open()))
            lines = r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(lines, Does.Contain("App Version: 26.8.1"), "the app's version, as About shows it");
            Assert.That(lines, Does.Contain("Build Info: " + AppInfo), "the app's version and its commit");
            Assert.That(lines.Where(l => l.StartsWith("App Version", StringComparison.Ordinal) || l.StartsWith("Build Info", StringComparison.Ordinal)),
                Has.None.Contains("1.0.0"), "a library's version is not the app's");
        });
    }

    [Test]
    public async Task A_report_sent_names_the_apps_build()
    {
        const string zipName = "bugreport_version_2026-12-26_230000.zip";
        using (var z = ZipFile.Open(Path.Combine(_dir, zipName), ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("system_info.txt").Open())) w.Write("App Version: 26.8.1\n");
        using var service = new MetaService();
        var outbox = new BugReportOutbox(_dir, service, new Uri("https://reports.example/v1/reports"), () => new DateTime(2026, 12, 26, 23, 0, 0, DateTimeKind.Utc));
        outbox.Enqueue(zipName, new BugReportMeta("title", "description", "", "en"));

        await outbox.SendDueAsync();

        using var meta = JsonDocument.Parse(service.Meta.Single());
        Assert.That(meta.RootElement.GetProperty("version").GetString(), Is.EqualTo(AppInfo));
    }

    private sealed class MetaService : HttpMessageHandler
    {
        public List<string> Meta { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            foreach (var part in (MultipartFormDataContent)request.Content!)
                if (part.Headers.ContentDisposition?.Name?.Trim('"') == "meta") Meta.Add(await part.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{\"issue\":1,\"url\":\"u\"}") };
        }
    }

    /// <summary>An assembly named <paramref name="name"/> carrying <paramref name="informationalVersion"/>, loaded in
    /// this process as the app's head is in the app's.</summary>
    private static Assembly Head(string name, string informationalVersion)
    {
        var attribute = new CustomAttributeBuilder(
            typeof(AssemblyInformationalVersionAttribute).GetConstructor(new[] { typeof(string) })!,
            new object[] { informationalVersion });
        return AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.RunAndCollect, new[] { attribute });
    }
}
