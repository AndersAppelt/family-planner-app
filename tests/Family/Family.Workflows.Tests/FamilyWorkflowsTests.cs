using System.Reflection;
using System.Text.RegularExpressions;
using Aula.Tools;
using KampKlar.Tools;
using ModelContextProtocol.Server;
using Outlook.Tools;

namespace Family.Workflows.Tests;

[TestFixture]
public class FamilyWorkflowsTests
{
    [Test]
    public void WeekOverview_IsTheWorkflowText() =>
        Assert.That(FamilyWorkflows.WeekOverview(), Does.StartWith("# Week overview"));

    // The workflow names tools in plain text; a renamed tool would otherwise break it silently.
    [Test]
    public void WeekOverview_NamesOnlyToolsTheServerHas()
    {
        HashSet<string> tools = [.. new[] { typeof(AulaTools), typeof(KampKlarTools), typeof(KampKlarSignUpTools), typeof(OutlookTools) }
            .SelectMany(type => type.GetMethods())
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()];

        List<string> named = [.. Regex.Matches(FamilyWorkflows.WeekOverview(), @"`((?:aula|kampklar|outlook)_[a-z_]+)`")
            .Select(match => match.Groups[1].Value).Distinct()];

        Assert.Multiple(() =>
        {
            Assert.That(named, Is.SupersetOf(new[] { "outlook_list_events", "kampklar_list_activities",
                "kampklar_list_changes", "aula_list_events", "aula_read_weekly_letters", "aula_get_attachment" }));
            Assert.That(named, Is.SubsetOf(tools.Append("aula_calendar")));
        });
    }

    // The notes correct earlier misreadings; a workflow that skips them makes the same mistake again.
    [Test]
    public void EveryWorkflow_ReadsTheFamilyNotes() =>
        Assert.That(new[] { FamilyWorkflows.WeekOverview(), AulaWorkflows.Calendar(), KampKlarWorkflows.Calendar() },
            Has.All.Contain("`family_list_notes`"));

    // The week overview only reads; a write tool in its text would let it change the family's data.
    [Test]
    public void WeekOverview_NamesNoWriteTool() =>
        Assert.That(FamilyWorkflows.WeekOverview(), Does.Not.Contain("outlook_add_event")
            .And.Not.Contain("outlook_change_event").And.Not.Contain("outlook_remove_event")
            .And.Not.Contain("kampklar_sign_up").And.Not.Contain("kampklar_sign_off"));
}
