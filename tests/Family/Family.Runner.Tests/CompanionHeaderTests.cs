using Family.Host;
using Family.Runner.Web;

namespace Family.Runner.Tests;

[TestFixture]
public sealed class CompanionHeaderTests
{
    [Test]
    public void SaysNothingWhenNoConnectorNeedsASignIn()
    {
        ConnectorStatus[] states = [Status("School", ConnectorState.Ready), Status("Club", ConnectorState.Off), Status("Calendar", ConnectorState.Failed)];

        Assert.That(CompanionHeader.SignInNote(states), Is.Null);
    }

    [Test]
    public void NamesTheOneConnectorThatNeedsASignIn()
    {
        ConnectorStatus[] states = [Status("School", ConnectorState.NeedsSignIn), Status("Club", ConnectorState.Ready)];

        Assert.That(CompanionHeader.SignInNote(states), Is.EqualTo("School needs a sign-in on the family computer"));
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

        Assert.That(CompanionHeader.SignInNote(states), Is.EqualTo("School, Club and Calendar need a sign-in on the family computer"));
    }

    private static ConnectorStatus Status(string name, ConnectorState state) => new(name, state, "");
}
