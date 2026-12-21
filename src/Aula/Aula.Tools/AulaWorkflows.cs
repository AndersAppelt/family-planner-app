using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Aula.Tools;

/// <summary>
/// Aula's workflows, served as MCP prompts: plain instructions the AI follows with the family MCP server's tools.
/// Each text is a Markdown file in Workflows/, built into the assembly so the published server carries its own copy.
/// </summary>
[McpServerPromptType]
public static class AulaWorkflows
{
    [McpServerPrompt(Name = "aula_calendar", Title = "Aula into the calendar")]
    [Description("Finds the events and deadlines in Aula's calendar, weekly letters, messages and posts, and proposes " +
        "them for the assistant's Outlook calendar: adds, changes and removes events only after the family says yes.")]
    public static string Calendar() => Text("aula-calendar.md");

    internal static string Text(string name)
    {
        // A missing resource is a build mistake, not something to handle at run time.
        using Stream stream = typeof(AulaWorkflows).Assembly.GetManifestResourceStream($"Workflows/{name}")
            ?? throw new InvalidOperationException($"The workflow {name} is not built into Aula.Tools.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
