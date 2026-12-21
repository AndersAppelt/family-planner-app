using Family.Core;

namespace Family.Host.Tests;

[TestFixture]
public sealed class AssistantSettingsTests
{
    [TestCase("http://localhost:1234/v1")]
    [TestCase("http://127.0.0.1:1234/v1")]
    [TestCase("http://[::1]:1234/v1")]
    [TestCase("http://192.168.1.20:1234/v1")]
    [TestCase("http://10.0.0.5:1234/v1")]
    [TestCase("http://172.16.0.1:1234/v1")]
    [TestCase("http://172.31.255.1:1234/v1")]
    [TestCase("https://desktop.local:1234/v1")]
    public void HomeNetworkEndpoint_IsAccepted(string endpoint) =>
        Assert.That(Code(AssistantSettings.Create(endpoint, null)), Is.EqualTo("ok"));

    [TestCase("http://8.8.8.8/v1")]
    [TestCase("http://172.32.0.1/v1")]
    [TestCase("https://api.example.com/v1")]
    [TestCase("http://localhost.example.com/v1")]
    public void OtherEndpoint_IsRefused(string endpoint) =>
        Assert.That(Code(AssistantSettings.Create(endpoint, null)), Is.EqualTo("assistant.endpoint_not_allowed"));

    [TestCase("")]
    [TestCase("localhost:1234")]
    [TestCase("ftp://localhost/v1")]
    public void NotAnHttpAddress_IsInvalid(string endpoint) =>
        Assert.That(Code(AssistantSettings.Create(endpoint, null)), Is.EqualTo("assistant.invalid_endpoint"));

    [Test]
    public void BlankModel_IsNone() =>
        Assert.That(AssistantSettings.Create("http://localhost:1234/v1", "  ") switch
        {
            AssistantSettings settings => settings.Model,
            Error error => error.Code,
        }, Is.Null);

    private static string Code(Result<AssistantSettings> result) => result switch
    {
        AssistantSettings => "ok",
        Error error => error.Code,
    };
}
