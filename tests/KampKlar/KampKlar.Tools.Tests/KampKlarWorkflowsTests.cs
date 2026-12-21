using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Outlook.Tools;

namespace KampKlar.Tools.Tests;

[TestFixture]
public class KampKlarWorkflowsTests
{
    [Test]
    public void Calendar_IsTheWorkflowText() =>
        Assert.That(KampKlarWorkflows.Calendar(), Does.StartWith("# KampKlar into the calendar"));

    // The workflow names tools in plain text; a renamed tool would otherwise break it silently.
    [Test]
    public void Calendar_NamesOnlyToolsTheServerHas()
    {
        HashSet<string> tools = [.. new[] { typeof(KampKlarTools), typeof(KampKlarSignUpTools), typeof(OutlookTools) }
            .SelectMany(type => type.GetMethods())
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()];

        List<string> named = [.. Regex.Matches(KampKlarWorkflows.Calendar(), @"`((?:kampklar|outlook)_[a-z_]+)`")
            .Select(match => match.Groups[1].Value).Distinct()];

        Assert.Multiple(() =>
        {
            Assert.That(named, Is.SupersetOf(new[] { "kampklar_list_activities", "outlook_list_events", "outlook_add_event",
                "outlook_change_event", "outlook_remove_event" }));
            Assert.That(named, Is.SubsetOf(tools));
        });
    }
}
