using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Outlook.Tools;

namespace Aula.Tools.Tests;

[TestFixture]
public class AulaWorkflowsTests
{
    [Test]
    public void Calendar_IsTheWorkflowText() =>
        Assert.That(AulaWorkflows.Calendar(), Does.StartWith("# Aula into the calendar"));

    // The workflow names tools in plain text; a renamed tool would otherwise break it silently.
    [Test]
    public void Calendar_NamesOnlyToolsTheServerHas()
    {
        HashSet<string> tools = [.. new[] { typeof(AulaTools), typeof(OutlookTools) }
            .SelectMany(type => type.GetMethods())
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()];

        List<string> named = [.. Regex.Matches(AulaWorkflows.Calendar(), @"`((?:aula|outlook)_[a-z_]+)`")
            .Select(match => match.Groups[1].Value).Distinct()];

        Assert.Multiple(() =>
        {
            Assert.That(named, Is.SupersetOf(new[] { "aula_status", "aula_list_events", "aula_read_weekly_letters",
                "aula_read_thread", "aula_read_post", "aula_get_attachment", "outlook_list_events", "outlook_add_event",
                "outlook_change_event", "outlook_remove_event" }));
            Assert.That(named, Is.SubsetOf(tools));
        });
    }
}
