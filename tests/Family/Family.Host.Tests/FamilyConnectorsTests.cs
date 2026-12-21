namespace Family.Host.Tests;

[TestFixture]
public sealed class FamilyConnectorsTests
{
    [Test]
    public void KnowsTheConnectors() =>
        Assert.That(FamilyConnectors.All("data").Select(connector => connector.Name), Is.EqualTo(new[] { "Aula", "Outlook", "KampKlar" }));
}
