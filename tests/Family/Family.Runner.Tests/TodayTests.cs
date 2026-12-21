using Family.Runner.Web;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class TodayTests
{
    [Test, SetCulture("en")]
    public void ShowsTheDateAndTimeInDanishTime()
    {
        // 16:30 UTC is 17:30 in Copenhagen in winter.
        Assert.That(Today.When(new DateTimeOffset(2026, 12, 18, 16, 30, 0, TimeSpan.Zero)), Is.EqualTo("Fri 18 Dec, 17:30"));
    }

    [Test, SetCulture("en")]
    public void ShowsTheDateAloneWhenThereIsNoTime()
    {
        Assert.That(Today.When(new DateTimeOffset(2027, 1, 8, 0, 0, 0, TimeSpan.FromHours(1))), Is.EqualTo("Fri 8 Jan"));
    }

    [Test, SetCulture("da")]
    public void ShowsTheDateInTheScreensLanguage()
    {
        Assert.That(Today.When(new DateTimeOffset(2026, 12, 18, 16, 30, 0, TimeSpan.Zero)), Is.EqualTo("fre. 18 dec., 17.30"));
    }
}
