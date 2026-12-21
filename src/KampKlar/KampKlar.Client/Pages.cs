using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Family.Core;

namespace KampKlar.Client;

/// <summary>
/// A child the logged-in parent is contact person for, from the chooser on MyTeams.aspx.
/// <see cref="SelectTarget"/> is the postback target that opens the child's team page.
/// </summary>
public sealed record Child(string Name, string Team, string Club, string SelectTarget);

/// <summary>How many players have a status on an activity, such as ("Tilmeldt", 14) or ("Udtaget", 6).</summary>
public sealed record StatusCount(string Status, int Count);

/// <summary>
/// One activity on a child's team page. <see cref="MyStatus"/> is the child's own status as KampKlar writes it:
/// "Tilmeldt", "Frameldt", "Ikke svaret" or "Udtaget". Times are local; a missing time is null.
/// <see cref="MeetingPlace"/> is where to meet, such as "Omklædning 6"; <see cref="Pool"/> names a tournament's pool.
/// </summary>
public sealed record Activity(
    long Id, string Title, string Type, DateOnly Date, TimeOnly? Start, TimeOnly? End, TimeOnly? MeetingTime, string? MeetingPlace,
    string? Pool, string MyStatus, List<StatusCount> Counts);

/// <summary>A child's team page: the team, its club and its coming (and most recent) activities.</summary>
public sealed record TeamPage(string Team, string Club, List<Activity> Activities);

/// <summary>Someone on an activity's participant list, under the status they have, such as "Udtaget".</summary>
public sealed record Participant(string Name, string Status, bool IsCoach);

/// <summary>
/// What an activity's own pages add to the team page. <see cref="StatusInfo"/> is KampKlar's sentence about the child's
/// status, such as "Er udtaget til denne kamp", or null. <see cref="Replies"/> are the replies the child can give
/// now, such as "Tilmeld", "Frameld" or "Til rådighed"; none most likely means sign-up has closed.
/// </summary>
public sealed record ActivityDetails(long Id, string? StatusInfo, List<string> Replies, List<Participant> Participants);

/// <summary>A child's team page with the details of each activity on it, in the same order.</summary>
public sealed record ChildActivities(Child Child, TeamPage Team, List<ActivityDetails> Details);

/// <summary>Reads mit.dbu.dk's WebForms pages. Element ids are the contract; a missing one is an unexpected page.</summary>
internal static partial class Pages
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "maj", "jun", "jul", "aug", "sep", "okt", "nov", "dec"];

    internal static IDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    /// <summary>The form's hidden fields (view state and friends), which every postback must send back.</summary>
    internal static Dictionary<string, string> HiddenFields(IDocument page) =>
        page.QuerySelectorAll("form input[type=hidden]")
            .Where(input => input.GetAttribute("name") is { Length: > 0 })
            .GroupBy(input => input.GetAttribute("name")!)
            .ToDictionary(group => group.Key, group => group.First().GetAttribute("value") ?? "");

    // Columns: Holdnavn (a postback link), Afdeling, Sportsgren, Køn, Klub, Kontaktperson for.
    internal static Result<List<Child>> Children(IDocument page)
    {
        if (page.GetElementById("ctl00_cphMain_rgPlayerContact") is not IElement grid)
        {
            return new Error("kampklar.unexpected_response", "The team chooser on MyTeams.aspx has no list of children.");
        }

        List<Child> children = [];
        foreach (IElement row in grid.QuerySelectorAll("tr.rgRow, tr.rgAltRow"))
        {
            IElement[] cells = [.. row.Children.Where(cell => cell.LocalName == "td")];
            string? target = cells.Length == 6 ? PostbackTarget(cells[0].QuerySelector("a")?.GetAttribute("href")) : null;
            if (target is null)
            {
                return new Error("kampklar.unexpected_response", "A row in the team chooser is not laid out as expected.");
            }

            children.Add(new Child(Text(cells[5]), Text(cells[0]), Text(cells[4]), target));
        }

        return children;
    }

    internal static Result<TeamPage> Team(IDocument page, DateOnly today)
    {
        if (page.GetElementById("cphMain_lblTeam") is not IElement team || page.GetElementById("cphMain_lblClubName") is not IElement club)
        {
            return new Error("kampklar.unexpected_response", "The team page has no team or club name.");
        }

        List<Activity> activities = [];
        foreach (IElement item in page.QuerySelectorAll("div.activityItem"))
        {
            if (ParseActivity(item, today) is not Activity activity)
            {
                return new Error("kampklar.unexpected_response", $"An activity on the team page is not laid out as expected ({item.Id}).");
            }

            activities.Add(activity);
        }

        return new TeamPage(Text(team), Text(club), activities);
    }

    /// <summary>
    /// The activity tab (PlayerActivity.aspx) and the participants tab (PlayerActivityParticipants.aspx) of one activity.
    /// The activity tab says whose status it shows; it must be <paramref name="child"/>'s.
    /// </summary>
    internal static Result<ActivityDetails> Details(long id, Child child, IDocument activity, IDocument participants)
    {
        if (activity.GetElementById("cphMain_lblMyStatus") is not IElement myStatus
            || participants.GetElementById("cphMain_divParticipants") is not IElement list)
        {
            return new Error("kampklar.unexpected_response", $"The pages of activity {id} have no status or participant list.");
        }

        // "Status for <child's full name>"; the chooser may show a shorter form of the name.
        if (!Text(myStatus).Contains(child.Name, StringComparison.OrdinalIgnoreCase))
        {
            return new Error("kampklar.wrong_child", $"Activity {id} showed another child's status than {child.Name}'s.");
        }

        List<string> replies = [.. activity.QuerySelectorAll("button[id^='cphMain_rptStatusButton_btn_']").Select(Text).Where(reply => reply.Length > 0)];
        string? statusInfo = activity.GetElementById("cphMain_lblStatusInfo") is IElement info && Text(info) is { Length: > 0 } sentence ? sentence : null;

        // The list is one run of people: a status divider starts a group, and a coach line starts the coaches.
        List<Participant> people = [];
        string status = "";
        bool coaches = false;
        foreach (IElement item in list.QuerySelectorAll("ul.playerlist > li"))
        {
            if (item.QuerySelector("[id^='cphMain_rptTeamActivityPersons_lblSignupName_']") is IElement divider)
            {
                status = Text(divider);
            }

            coaches |= item.QuerySelector(".coachLine") is not null;
            if (item.QuerySelector("[id^='cphMain_rptTeamActivityPersons_lblName_']") is IElement name)
            {
                bool isCoach = coaches || item.QuerySelector("[id^='cphMain_rptTeamActivityPersons_imgTeamPerson_']") is not null;
                // Coaches come after the players' last divider, so their status is only in their (hidden) status icon.
                string? icon = item.QuerySelector("[id^='cphMain_rptTeamActivityPersons_imgStatus_']")?.GetAttribute("src");
                people.Add(new Participant(Text(name), isCoach ? IconStatus(icon) ?? status : status, isCoach));
            }
        }

        return new ActivityDetails(id, statusInfo, replies, people);
    }

    /// <summary>
    /// The postback target of <paramref name="reply"/>'s button on the activity tab, such as
    /// "ctl00$cphMain$rptStatusButton$ctl01$btn". Refused when the page shows another child or doesn't offer the reply,
    /// which includes a closed sign-up (no buttons at all).
    /// </summary>
    internal static Result<string> ReplyTarget(long id, Child child, IDocument activity, string reply)
    {
        if (activity.GetElementById("cphMain_lblMyStatus") is not IElement myStatus)
        {
            return new Error("kampklar.unexpected_response", $"The page of activity {id} has no status.");
        }

        if (!Text(myStatus).Contains(child.Name, StringComparison.OrdinalIgnoreCase))
        {
            return new Error("kampklar.wrong_child", $"Activity {id} showed another child's status than {child.Name}'s.");
        }

        IElement[] buttons = [.. activity.QuerySelectorAll("button[id^='cphMain_rptStatusButton_btn_']")];
        if (buttons.FirstOrDefault(button => Text(button) == reply) is not IElement chosen)
        {
            string offered = buttons.Length == 0 ? "none: sign-up is probably closed" : string.Join(", ", buttons.Select(Text));
            return new Error("kampklar.reply_not_offered", $"Activity {id} doesn't offer \"{reply}\" for {child.Name} now. Offered: {offered}.");
        }

        return PostbackTarget(chosen.GetAttribute("onclick")) is string target
            ? target
            : new Error("kampklar.unexpected_response", $"The \"{reply}\" button of activity {id} has no postback.");
    }

    private static string? IconStatus(string? icon) => icon?.ToLowerInvariant() switch
    {
        string path when path.EndsWith("check_green.png", StringComparison.Ordinal) => "Tilmeldt",
        string path when path.EndsWith("nope_red.png", StringComparison.Ordinal) => "Frameldt",
        string path when path.EndsWith("qmark_gray.png", StringComparison.Ordinal) => "Ikke svaret",
        string or null => null,
    };

    private static Activity? ParseActivity(IElement item, DateOnly today)
    {
        string? Field(string name) => item.QuerySelector($"[id^='cphMain_rptActivityList_{name}_']") is IElement element ? Text(element) : null;

        if (item.QuerySelector("a[id^='cphMain_rptActivityList_hlName_']") is not IElement link
            || ActivityId().Match(link.GetAttribute("href") ?? "") is not { Success: true } id
            || Field("lblActivityName") is not string type
            || Field("lblSignUpStatus") is not string status
            || DateOf(Field("lblDate"), Field("lblMonth"), today) is not DateOnly date)
        {
            return null;
        }

        Match times = TimeRange().Match(Field("lblDatetime") ?? "");
        Match meeting = Meeting().Match(Field("lblMeetingDateTime") ?? "");
        List<StatusCount> counts = [.. item.QuerySelectorAll("span.status[title]")
            .Select(count => int.TryParse(Text(count), out int number) ? new StatusCount(count.GetAttribute("title")!, number) : null)
            .OfType<StatusCount>()];
        return new Activity(long.Parse(id.Groups[1].Value, CultureInfo.InvariantCulture), Text(link), type, date,
            times.Success ? TimeOf(times.Groups[1].Value) : null, times.Success ? TimeOf(times.Groups[2].Value) : null,
            meeting.Groups[1].Success ? TimeOf(meeting.Groups[1].Value) : null,
            meeting.Groups[2].Success ? meeting.Groups[2].Value.Trim() : null,
            Field("lblRowAndPool") is { Length: > 0 } pool ? pool : null, status, counts);
    }

    // The page shows day and month only. Its list runs from the last few days into the coming months, so the year
    // is the one that puts the date nearest today.
    internal static DateOnly? DateOf(string? day, string? month, DateOnly today)
    {
        int monthNumber = Array.IndexOf(Months, month?.ToLowerInvariant()) + 1;
        if (monthNumber == 0 || !int.TryParse(day, out int dayNumber))
        {
            return null;
        }

        return new[] { today.Year - 1, today.Year, today.Year + 1 }
            .Where(year => dayNumber <= DateTime.DaysInMonth(year, monthNumber))
            .Select(year => new DateOnly(year, monthNumber, dayNumber))
            .OrderBy(date => Math.Abs(date.DayNumber - today.DayNumber))
            .Cast<DateOnly?>()
            .FirstOrDefault();
    }

    private static TimeOnly TimeOf(string text) => TimeOnly.ParseExact(text, "H:mm", CultureInfo.InvariantCulture);

    private static string? PostbackTarget(string? href) =>
        href is not null && Postback().Match(href) is { Success: true } match ? match.Groups[1].Value : null;

    private static string Text(IElement element) => Whitespace().Replace(element.TextContent, " ").Trim();

    [GeneratedRegex(@"activityid=(\d+)")]
    private static partial Regex ActivityId();

    // "Torsdag kl. 16:30 - 18:00"
    [GeneratedRegex(@"(\d{1,2}:\d{2})\s*-\s*(\d{1,2}:\d{2})")]
    private static partial Regex TimeRange();

    // "Mødetid: 16:15 (Omklædning 6)", or only "(Klubhuset)" when there is no meeting time.
    [GeneratedRegex(@"^(?:Mødetid:\s*(\d{1,2}:\d{2}))?\s*(?:\((.*)\))?$")]
    private static partial Regex Meeting();

    [GeneratedRegex(@"__doPostBack\('([^']+)'")]
    private static partial Regex Postback();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
