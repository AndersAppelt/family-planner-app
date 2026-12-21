using System.ComponentModel;
using ModelContextProtocol.Server;

namespace KampKlar.Tools;

/// <summary>
/// KampKlar's workflows, served as MCP prompts: plain instructions the AI follows with the family MCP server's tools.
/// Each text is a Markdown file in Workflows/, built into the assembly so the published server carries its own copy.
/// </summary>
[McpServerPromptType]
public static class KampKlarWorkflows
{
    [McpServerPrompt(Name = "kampklar_calendar", Title = "KampKlar into the calendar")]
    [Description("Puts the KampKlar activities the children are going to in the assistant's Outlook calendar and keeps " +
        "them right: adds, moves and removes events without asking, then reports.")]
    public static string Calendar() => Text("kampklar-calendar.md");

    internal static string Text(string name)
    {
        // A missing resource is a build mistake, not something to handle at run time.
        using Stream stream = typeof(KampKlarWorkflows).Assembly.GetManifestResourceStream($"Workflows/{name}")
            ?? throw new InvalidOperationException($"The workflow {name} is not built into KampKlar.Tools.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
