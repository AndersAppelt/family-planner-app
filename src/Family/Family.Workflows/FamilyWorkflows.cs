using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Family.Workflows;

/// <summary>
/// Workflows that span several connectors, served as MCP prompts: plain instructions the AI follows with the family
/// MCP server's tools. Each text is a Markdown file in Workflows/, built into the assembly so the published server
/// carries its own copy.
/// </summary>
[McpServerPromptType]
public static class FamilyWorkflows
{
    [McpServerPrompt(Name = "week_overview", Title = "Week overview")]
    [Description("Gathers the next seven days from the Outlook calendars, Aula and KampKlar into one day-by-day page: " +
        "what happens when, what to bring, unanswered invites, and clashes to plan around. Reads only.")]
    public static string WeekOverview() => Text("week-overview.md");

    internal static string Text(string name)
    {
        // A missing resource is a build mistake, not something to handle at run time.
        using Stream stream = typeof(FamilyWorkflows).Assembly.GetManifestResourceStream($"Workflows/{name}")
            ?? throw new InvalidOperationException($"The workflow {name} is not built into Family.Workflows.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
