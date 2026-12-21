using Family.Host;
using Family.Runner.Web;
using Microsoft.Extensions.Localization;

namespace Family.Runner.Tests;

[TestFixture, SetCulture("en"), SetUICulture("en")]
public sealed class CompanionHeaderTests
{
    [Test]
    public void SaysNothingWhenNoConnectorNeedsASignIn()
    {
        ConnectorStatus[] states = [Status("School", ConnectorState.Ready), Status("Club", ConnectorState.Off), Status("Calendar", ConnectorState.Failed)];

        Assert.That(CompanionHeader.SignInNote(states, Text), Is.Null);
    }

    [Test]
    public void NamesTheOneConnectorThatNeedsASignIn()
    {
        ConnectorStatus[] states = [Status("School", ConnectorState.NeedsSignIn), Status("Club", ConnectorState.Ready)];

        Assert.That(CompanionHeader.SignInNote(states, Text), Is.EqualTo("School needs a sign-in on the family computer"));
    }

    [Test]
    public void NamesEveryConnectorThatNeedsASignIn()
    {
        ConnectorStatus[] states =
        [
            Status("School", ConnectorState.NeedsSignIn),
            Status("Club", ConnectorState.NeedsSignIn),
            Status("Calendar", ConnectorState.NeedsSignIn),
        ];

        Assert.That(CompanionHeader.SignInNote(states, Text), Is.EqualTo("School, Club and Calendar need a sign-in on the family computer"));
    }

    [Test, SetCulture("da"), SetUICulture("da")]
    public void NamesThemInTheScreensLanguage()
    {
        ConnectorStatus[] states = [Status("School", ConnectorState.NeedsSignIn), Status("Club", ConnectorState.NeedsSignIn)];

        Assert.That(CompanionHeader.SignInNote(states, Text), Is.EqualTo("School og Club skal logges ind på familiens computer"));
    }

    private static readonly IStringLocalizer Text = Texts.Of<CompanionHeader>();

    private static ConnectorStatus Status(string name, ConnectorState state) => new(name, state, "");
}
