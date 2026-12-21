using Family.Core;

namespace KampKlar.Client.Tests;

[TestFixture]
public class PagesTests
{
    private static readonly DateOnly Today = new(2026, 12, 4);

    [Test]
    public void Children_ReadsEachChildTheParentIsContactFor_NotTheTeamsTheyCoach()
    {
        List<Child> children = Value(Pages.Children(Pages.Parse(Sample("MyTeams.html"))));

        Assert.That(children, Is.EqualTo(new[]
        {
            new Child("Alma Eksempel", "U12 Piger (2015) - Eksempel", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl04$ctl00"),
            new Child("Bea Eksempel", "U10 Piger", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00"),
        }));
    }

    [Test]
    public void HiddenFields_AreTheFormsViewState()
    {
        Dictionary<string, string> fields = Pages.HiddenFields(Pages.Parse(Sample("MyTeams.html")));

        Assert.Multiple(() =>
        {
            Assert.That(fields["__VIEWSTATE"], Is.EqualTo("fake-view-state"));
            Assert.That(fields["__EVENTVALIDATION"], Is.EqualTo("fake-event-validation"));
            Assert.That(fields, Has.Count.EqualTo(5));
        });
    }

    [Test]
    public void Team_ReadsTheTeamAndEveryActivity()
    {
        TeamPage team = Value(Pages.Team(Pages.Parse(Sample("PlayerTeam.html")), Today));

        Assert.Multiple(() =>
        {
            Assert.That((team.Team, team.Club), Is.EqualTo(("U10 Piger", "Eksempel IF")));
            Assert.That(team.Activities.Select(activity => activity.Id), Is.EqualTo(new long[] { 1000001, 1000002, 1000003, 1000004 }));
            Assert.That(team.Activities.Select(activity => activity.MyStatus), Is.EqualTo(new[] { "Udtaget", "Ikke svaret", "Frameldt", "Tilmeldt" }));
        });
    }

    [Test]
    public void Team_Tournament_HasTimesMeetingPoolAndCounts()
    {
        Activity tournament = Value(Pages.Team(Pages.Parse(Sample("PlayerTeam.html")), Today)).Activities[0];

        Assert.Multiple(() =>
        {
            Assert.That(tournament.Title, Is.EqualTo("Stævne: Eksempelhallen - indendørs"));
            Assert.That(tournament.Type, Is.EqualTo("DBU-Stævne"));
            Assert.That(tournament.Date, Is.EqualTo(new DateOnly(2026, 12, 5)));
            Assert.That((tournament.Start, tournament.End), Is.EqualTo((new TimeOnly(11, 50), new TimeOnly(13, 50))));
            Assert.That((tournament.MeetingTime, tournament.MeetingPlace), Is.EqualTo((new TimeOnly(10, 35), "Klubhuset")));
            Assert.That(tournament.Pool, Is.EqualTo("U10 Piger B2 INDE (2017) - (5/12-2026) - Pulje 94"));
            Assert.That(tournament.Counts, Is.EqualTo(new[]
            {
                new StatusCount("Ikke svaret", 15), new StatusCount("Til rådighed", 0), new StatusCount("Udtaget", 6),
                new StatusCount("Frameldt", 5), new StatusCount("Tilmeldte trænere", 0),
            }));
        });
    }

    [Test]
    public void Team_MissingMeetingTimeOrPlace_IsNull()
    {
        List<Activity> activities = Value(Pages.Team(Pages.Parse(Sample("PlayerTeam.html")), Today)).Activities;

        Assert.Multiple(() =>
        {
            Assert.That((activities[2].MeetingTime, activities[2].MeetingPlace, activities[2].Pool), Is.EqualTo(((TimeOnly?)null, (string?)null, (string?)null)));
            Assert.That((activities[3].MeetingTime, activities[3].MeetingPlace), Is.EqualTo(((TimeOnly?)null, "Klubhuset")));
            Assert.That(activities[3].Counts, Is.Empty);
        });
    }

    [TestCase("06", "jan", "2026-12-04", "2027-01-06")]
    [TestCase("03", "dec", "2027-01-02", "2026-12-03")]
    [TestCase("05", "dec", "2026-12-04", "2026-12-05")]
    [TestCase("29", "feb", "2027-12-01", "2028-02-29")]
    public void DateOf_PicksTheYearNearestToday(string day, string month, string today, string expected) =>
        Assert.That(Pages.DateOf(day, month, DateOnly.Parse(today)), Is.EqualTo(DateOnly.Parse(expected)));

    [TestCase("32", "dec")]
    [TestCase("05", "december")]
    [TestCase(null, "dec")]
    public void DateOf_NotADate_IsNull(string? day, string month) =>
        Assert.That(Pages.DateOf(day, month, Today), Is.Null);

    [TestCase("<html><body>Vedligeholdelse</body></html>")]
    [TestCase("""<div id="ctl00_cphMain_rgPlayerContact"><table><tr class="rgRow"><td>U10</td></tr></table></div>""")]
    public void Children_UnexpectedPage_ReturnsAnError(string html) =>
        Assert.That(ErrorCode(Pages.Children(Pages.Parse(html))), Is.EqualTo("kampklar.unexpected_response"));

    [Test]
    public void Team_ActivityWithoutStatus_ReturnsAnError()
    {
        string html = Sample("PlayerTeam.html").Replace("""<span id="cphMain_rptActivityList_lblSignUpStatus_1" class="Mystatus gray">Ikke svaret</span>""", "");

        Assert.That(ErrorCode(Pages.Team(Pages.Parse(html), Today)), Is.EqualTo("kampklar.unexpected_response"));
    }

    [Test]
    public void Team_NoTeamName_ReturnsAnError() =>
        Assert.That(ErrorCode(Pages.Team(Pages.Parse("<html><body></body></html>"), Today)), Is.EqualTo("kampklar.unexpected_response"));

    [Test]
    public void Details_ReadsRepliesAndParticipantsByStatus()
    {
        ActivityDetails details = Value(Details(Sample("PlayerActivity.html")));

        Assert.Multiple(() =>
        {
            Assert.That(details.Id, Is.EqualTo(1000001));
            Assert.That(details.StatusInfo, Is.Null);
            Assert.That(details.Replies, Is.EqualTo(new[] { "Frameld", "Til rådighed" }));
            Assert.That(details.Participants, Is.EqualTo(new[]
            {
                new Participant("Cille Prøve", "Udtaget", IsCoach: false),
                new Participant("Dorthe Prøve", "Udtaget", IsCoach: false),
                new Participant("Emma Prøve", "Frameldt", IsCoach: false),
                new Participant("Bea Eksempel", "Ikke svaret", IsCoach: false),
                new Participant("Frank Træner", "Tilmeldt", IsCoach: true),
            }));
        });
    }

    [Test]
    public void Details_NoReplyButtons_HasNoReplies()
    {
        string activity = Sample("PlayerActivity.html")
            .Replace("""<span id="cphMain_lblStatusInfo"></span>""", """<span id="cphMain_lblStatusInfo">Er udtaget til denne kamp</span>""");
        activity = System.Text.RegularExpressions.Regex.Replace(activity, "<button.*?</button>", "");

        ActivityDetails details = Value(Details(activity));

        Assert.Multiple(() =>
        {
            Assert.That(details.Replies, Is.Empty);
            Assert.That(details.StatusInfo, Is.EqualTo("Er udtaget til denne kamp"));
        });
    }

    [Test]
    public void Details_AnotherChildsStatus_ReturnsWrongChild() =>
        Assert.That(ErrorCode(Details(Sample("PlayerActivity.html").Replace("Status for Bea Eksempel", "Status for Alma Eksempel"))),
            Is.EqualTo("kampklar.wrong_child"));

    [Test]
    public void Details_NoParticipantList_ReturnsAnError() =>
        Assert.That(ErrorCode(Pages.Details(1000001, Bea, Pages.Parse(Sample("PlayerActivity.html")), Pages.Parse("<html></html>"))),
            Is.EqualTo("kampklar.unexpected_response"));

    [TestCase("Frameld", "ctl00$cphMain$rptStatusButton$ctl00$btn")]
    [TestCase("Til rådighed", "ctl00$cphMain$rptStatusButton$ctl01$btn")]
    public void ReplyTarget_IsTheReplyButtonsPostback(string reply, string target) =>
        Assert.That(Pages.ReplyTarget(1000001, Bea, Pages.Parse(Sample("PlayerActivity.html")), reply) switch
        {
            string found => found,
            Error error => error.Code,
        }, Is.EqualTo(target));

    [Test]
    public void ReplyTarget_ReplyNotOffered_SaysWhatIs() =>
        Assert.That(ReplyError(Sample("PlayerActivity.html"), "Tilmeld"), Is.EqualTo(
            "kampklar.reply_not_offered: Activity 1000001 doesn't offer \"Tilmeld\" for Bea Eksempel now. Offered: Frameld, Til rådighed."));

    [Test]
    public void ReplyTarget_NoButtons_SaysSignUpIsProbablyClosed() =>
        Assert.That(ReplyError(System.Text.RegularExpressions.Regex.Replace(Sample("PlayerActivity.html"), "<button.*?</button>", ""), "Frameld"),
            Does.EndWith("Offered: none: sign-up is probably closed."));

    [Test]
    public void ReplyTarget_AnotherChildsStatus_ReturnsWrongChild() =>
        Assert.That(ReplyError(Sample("PlayerActivity.html").Replace("Status for Bea Eksempel", "Status for Alma Eksempel"), "Frameld"),
            Does.StartWith("kampklar.wrong_child:"));

    private static string ReplyError(string activity, string reply) => Pages.ReplyTarget(1000001, Bea, Pages.Parse(activity), reply) switch
    {
        Error error => $"{error.Code}: {error.Message}",
        string target => $"target {target}",
    };

    private static readonly Child Bea = new("Bea Eksempel", "U10 Piger", "Eksempel IF", "ctl00$cphMain$rgPlayerContact$ctl00$ctl06$ctl00");

    private static Result<ActivityDetails> Details(string activity) =>
        Pages.Details(1000001, Bea, Pages.Parse(activity), Pages.Parse(Sample("PlayerActivityParticipants.html")));

    internal static string Sample(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Samples", name));

    private static T Value<T>(Result<T> result) where T : notnull => result switch
    {
        Error error => throw new AssertionException($"{error.Code}: {error.Message}"),
        T value => value,
    };

    private static string ErrorCode<T>(Result<T> result) where T : notnull => result switch
    {
        Error error => error.Code,
        T => throw new AssertionException("Expected an error."),
    };
}
