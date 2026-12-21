using System.Net;
using System.Text.RegularExpressions;

namespace Aula.Sync;

/// <summary>
/// Turns Aula's message, post and weekly letter HTML into plain text for tools and AIs: block tags become line breaks,
/// table cells are separated by " | ", list items start with "- ", and every other tag and attribute is dropped,
/// so links keep their text but lose their address.
/// </summary>
public static partial class HtmlText
{
    // shortcut: regexes, not an HTML parser; fine for Aula's simple editor HTML (div, p, br, span, strong, tables,
    // lists), upgrade if scripts, comments or tags inside attribute values show up.
    public static string ToText(string html)
    {
        string text = LineBreak().Replace(html, "\n");
        text = CellEnd().Replace(text, " | ");
        text = ListItem().Replace(text, "\n- ");
        text = AnyTag().Replace(text, "");
        text = WebUtility.HtmlDecode(text).Replace(' ', ' ');
        // Trims the " | " left after a row's last cell.
        IEnumerable<string> lines = text.Split('\n').Select(line => Spaces().Replace(line, " ").Trim(' ', '|'));
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    // A <br> just before a closing block tag ends the same line, so the two make one break.
    [GeneratedRegex(@"(<\s*br\s*/?\s*>\s*)?<\s*/\s*(div|p|tr|table|ul|ol|h[1-6])\s*>|<\s*br\s*/?\s*>",
        RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"<\s*/\s*t[dh]\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex CellEnd();

    [GeneratedRegex(@"<\s*li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
