// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// 2.5b of Plans/UTURN_PLANNER_BUILD_PLAN.md: every reason the planner gives the operator is in <c>en.json</c>, so it is
/// translated. A message is sentences, each a template with its values (<see cref="OperatorText"/>); each template is a key.
/// </summary>
[TestFixture]
public class PlannerWordsTests
{
    private static HashSet<string> Keys()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "i18n", "en.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!.Keys.ToHashSet();
    }

    private static IEnumerable<string> Templates(string wire) =>
        wire.Split(OperatorText.SentenceMark).Select(s => s.Split(OperatorText.ValueMark)[0]);

    [Test]
    public void Every_refusal_reason_is_a_key_of_en_json()
    {
        var keys = Keys();
        foreach (var reason in Enum.GetValues<RefusalReason>())
            foreach (var t in Templates(new TurnRefusal(reason, 16, 20).Text().Wire))
                Assert.That(keys, Does.Contain(t), reason.ToString());
    }

    [Test]
    public void What_the_operator_is_told_at_an_end_and_at_the_button_is_in_en_json()
    {
        var keys = Keys();
        var told = new List<string>();
        using (var rig = new PlannedTurnRig(PlannerCorpus.Cases().Single(c => c.Id == "Olival|AB 159 deg|6m-r6|soft|normal"),
                   configure: c => c.Guidance.MaxTurnLength = 12))
        {
            var start = rig.Planner!.Stretches(-6)[^1];
            rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
            rig.DriveUntil(r => r.YouTurnNotice != null, 4000);
            rig.Manual(true);
            rig.DriveUntil(r => r.YouTurnNotice != null, 3);
            told.AddRange(rig.RawNotices);
        }
        Assert.That(told, Has.Count.GreaterThanOrEqualTo(2), "a refusal at the end and one at the button");
        foreach (var wire in told)
            foreach (var t in Templates(wire))
                Assert.That(keys, Does.Contain(t), OperatorText.English(wire));
    }
}
