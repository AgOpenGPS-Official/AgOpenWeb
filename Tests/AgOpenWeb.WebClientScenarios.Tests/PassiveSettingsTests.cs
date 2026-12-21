// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.WebClientScenarios.Tests;

public partial class WebClientScenarioTests
{
    [Test]
    public async Task Passive_settings_round_trip_in_browser_and_show_inches_or_centimeters()
    {
        string root = Path.Combine(Path.GetTempPath(), "aow-passive-config-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var browsers = await Browsers.StartAsync();
            await using var rig = await WebClientRig.StartAsync(root);
            Assert.That(await rig.SetUpJobAsync(), Is.Null);
            await using var screen = await Screen.OpenAsync(browsers, rig, Device.Tablet10, "Passive settings");
            Assert.That(await screen.WaitReadyAsync(), Is.True);
            Assert.That(await screen.WaitForAsync("iHoldControl && isMetric()", 10000), Is.True);
            var page = screen.Page;
            await rig.ReadAsync(() => { rig.Vm.IsSimulatorDrivingSteering = false; return 0; });
            if (await page.Locator("#sim-launch").IsVisibleAsync())
                await page.Locator("#sim-launch").TapAsync();
            await page.Locator("#drill-open").TapAsync();
            // The render-pull map must show the same displacement as the virtual receiver.
            const string lateral = "((tick.tool.e-tick.hitchE)*Math.cos(tick.tool.heading)-(tick.tool.n-tick.hitchN)*Math.sin(tick.tool.heading))";
            double baseline = await page.EvaluateAsync<double>(lateral);
            await page.Locator("#drill-lab [data-slip='-25,0,80,2']").TapAsync();
            await page.Locator("#drill-lab > label input").Last.FillAsync("0");
            await page.Locator("#drill-apply").TapAsync();
            Assert.That(await screen.WaitForAsync(FormattableString.Invariant($"Math.abs({lateral} - ({baseline}) + 0.25) < 0.01"), 7000), Is.True);
            await page.Locator("#drill-lab [data-slip='0,30,100,2']").TapAsync();
            await page.Locator("#drill-apply").TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.drill[1] === 30", 5000), Is.True);
            Assert.That(await rig.ReadAsync(() => rig.Store.Simulator.Drill?.PeriodMeters), Is.EqualTo(100));
            await page.Locator("#drill-lab [data-slip='0,0,80,0']").TapAsync();
            await page.Locator("#drill-apply").TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.drill[1] === 0", 5000), Is.True);
            await rig.ReadAsync(() => {
                rig.Store.Tool.IsToolRearFixed = false;
                rig.Store.Tool.IsToolFrontFixed = false;
                rig.Store.Tool.IsToolTrailing = true;
                rig.Store.Tool.TrailingHitchLength = 6;
                return 0;
            });
            await page.Locator("#drill-close").TapAsync();
            var wheel = page.Locator("#rn-passive");
            Assert.That(await screen.WaitForAsync("!config.tool.continuousDraftEnabled && showImplementGlobe()", 5000), Is.True);
            var rect = (await wheel.BoundingBoxAsync())!;
            await page.Mouse.MoveAsync(rect.X + rect.Width/2, rect.Y + rect.Height/2);
            await page.Mouse.DownAsync();
            await page.Locator("#gain-popup").WaitForAsync(new() { Timeout = 7000 });
            await page.Mouse.UpAsync();
            await page.Locator("#gain-popup button").Last.TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.passiveAggressiveness === 105", 5000), Is.True);
            Assert.That(await rig.ReadAsync(() => rig.Store.Tool.ContinuousDraftEnabled), Is.False);
            await wheel.TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.continuousDraftEnabled", 5000), Is.True);
            await page.Locator("#drill-open").TapAsync();
            await page.Locator("#drill-receiver summary").TapAsync();
            await page.Locator("[data-rx='3']").TapAsync();
            Assert.That(await screen.WaitForAsync("tick.passiveData?.receiver === 3 && !showImplementGlobe() && !config.tool.continuousDraftEnabled", 5000), Is.True);
            await page.Locator("[data-rx='0']").TapAsync();
            Assert.That(await screen.WaitForAsync("tick.passiveData?.receiver === 0 && showImplementGlobe() && !config.tool.continuousDraftEnabled", 5000), Is.True);
            await page.Locator("#drill-close").TapAsync();
            await wheel.TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.continuousDraftEnabled", 5000), Is.True);
            await page.Locator("#ln-filemenu").TapAsync();
            await page.Locator("#fm-extras").TapAsync();
            await page.Locator("#extra-expand").TapAsync();
            var master = page.Locator("[data-extra=Master]");
            var antenna = page.Locator("[data-extra=Antenna]");
            await antenna.TapAsync();
            Assert.That(await screen.WaitForAsync("!passiveExtra('Antenna') && !showImplementGlobe()", 5000), Is.True);
            await master.TapAsync();
            Assert.That(await screen.WaitForAsync("!passiveExtra('Master') && !config.tool.continuousDraftEnabled", 5000), Is.True);
            Assert.That(await wheel.IsVisibleAsync(), Is.False);
            Assert.That(await antenna.IsDisabledAsync(), Is.True);
            Assert.That(await page.Locator("#drill-open").IsVisibleAsync(), Is.False);
            await page.EvaluateAsync("transport.send('config.set|tool.continuousDraftEnabled:1')");
            await master.TapAsync();
            Assert.That(await screen.WaitForAsync("passiveExtra('Master') && !passiveExtra('Antenna') && !config.tool.continuousDraftEnabled", 5000), Is.True);
            Assert.That(await rig.ReadAsync(() => rig.Store.Tool.PassiveAggressiveness), Is.EqualTo(105));
            await page.Locator("#forkextras .ln-closex").TapAsync();
            await wheel.TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.continuousDraftEnabled", 5000), Is.True);
            await wheel.TapAsync();
            Assert.That(await screen.WaitForAsync("!config.tool.continuousDraftEnabled", 5000), Is.True);
            await page.Locator("#ln-vehicle").TapAsync();
            await page.Locator("#vth-toolconfig").TapAsync();
            await page.Locator("#toolcfg [data-tab='tcs-passive']").TapAsync();

            const string enabled = "tool.continuousDraftEnabled";
            var toggle = page.Locator($"#tcs-passive button[data-key='{enabled}']");
            Assert.That(await toggle.TextContentAsync(), Is.EqualTo("Off"));
            await toggle.TapAsync();
            Assert.That(await screen.WaitForAsync("document.querySelector('#tcs-passive .cfg-tgl').classList.contains('active')", 5000), Is.True);
            Assert.That(await rig.ReadAsync(() => rig.Store.Tool.ContinuousDraftEnabled), Is.True);
            await toggle.TapAsync();
            Assert.That(await screen.WaitForAsync("!document.querySelector('#tcs-passive .cfg-tgl').classList.contains('active')", 5000), Is.True);
            Assert.That(await rig.ReadAsync(() => rig.Store.Tool.ContinuousDraftEnabled), Is.False);

            await page.Locator("#tcs-passive .drill-gain button").First.TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.passiveAggressiveness === 100", 5000), Is.True);
            await page.Locator("#tcs-passive button[data-key='tool.curveCompensation']").TapAsync();
            Assert.That(await screen.WaitForAsync("config.tool.curveCompensation === true", 5000), Is.True);
            Assert.That(await page.Locator("#preview-cal").TextContentAsync(), Is.EqualTo("Calibrate Implement"));
            await page.Locator("#passive-diagnostics summary").TapAsync();
            Assert.That(await screen.WaitForAsync("document.querySelectorAll('#passive-diagnostics output')[7].value.endsWith(' ms')", 5000), Is.True);
            await page.Locator("#passive-diagnostics summary").TapAsync();
            await page.Locator("#passive-mount summary").TapAsync();
            var imu = page.Locator("#tcs-passive button[data-key='tool.allowPandaTilt']");
            Assert.That(await imu.TextContentAsync(), Is.EqualTo("Off"));
            await imu.TapAsync();
            Assert.That(await screen.WaitForAsync("document.querySelector('#tcs-passive [data-key=\"tool.allowPandaTilt\"]').classList.contains('active')", 5000), Is.True);
            Assert.That(await rig.ReadAsync(() => rig.Store.Tool.AllowPandaTilt), Is.True);

            var settings = new (string Key, string Cm, double Meters, double Inches)[]
            {
                ("implementGpsAntennaForeAft", "-25.4", -.254, -10),
                ("implementGpsAntennaRight", "12.7", .127, 5),
                ("implementGpsAntennaHeight", "127", 1.27, 50),
                ("draftMaximumOffsetMeters", "50.8", .508, 20),
            };
            string Selector(string key) => $"#tcs-passive input[data-key='tool.{key}']";
            foreach (var (key, cm, _, _) in settings)
            {
                var input = page.Locator(Selector(key));
                await input.FillAsync(cm);
                await input.PressAsync("Tab");
            }

            double[] stored = await rig.ReadAsync(() => new[] { rig.Store.Tool.ImplementGpsAntennaForeAft,
                rig.Store.Tool.ImplementGpsAntennaRight, rig.Store.Tool.ImplementGpsAntennaHeight,
                rig.Store.Tool.DraftMaximumOffsetMeters });
            Assert.That(stored, Is.EqualTo(settings.Select(x => x.Meters)).Within(0.00001));
            await rig.ReadAsync(() => { rig.Store.IsMetric = false; return 0; });
            Assert.That(await screen.WaitForAsync("!isMetric()", 5000), Is.True);
            foreach (var (key, _, _, inches) in settings)
            {
                string input = $"Number(document.querySelector(\"{Selector(key)}\").value)";
                Assert.That(await screen.WaitForAsync(FormattableString.Invariant($"Math.abs({input} - ({inches})) < 0.001"), 5000), Is.True, key);
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
