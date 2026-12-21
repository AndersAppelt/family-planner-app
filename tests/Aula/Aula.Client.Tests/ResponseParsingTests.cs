using System.Text.Json;
using Family.Core;

namespace Aula.Client.Tests;

[TestFixture]
public class ResponseParsingTests
{
    [Test]
    public void OkEnvelope_ReturnsData()
    {
        Result<JsonElement> result = AulaClient.ParseResponse("""{ "status": { "code": 0, "message": "OK" }, "data": { "id": 42 } }""");

        int? id = result switch
        {
            JsonElement data => data.GetProperty("id").GetInt32(),
            Error => null,
        };
        Assert.That(id, Is.EqualTo(42));
    }

    [Test]
    public void ObjectWithoutDataProperty_ReturnsWholeObject()
    {
        Result<JsonElement> result = AulaClient.ParseResponse("""{ "name": "x" }""");

        string? name = result switch
        {
            JsonElement data => data.GetProperty("name").GetString(),
            Error => null,
        };
        Assert.That(name, Is.EqualTo("x"));
    }

    [TestCase("""{ "status": { "code": 448, "message": "Not logged in" }, "data": null }""")]
    [TestCase("<html>login page</html>")]
    [TestCase("[1, 2, 3]")]
    [TestCase("")]
    public void ErrorStatusNonObjectOrInvalidJson_IsUnexpectedResponse(string body)
    {
        string? code = AulaClient.ParseResponse(body) switch
        {
            Error error => error.Code,
            JsonElement => null,
        };
        Assert.That(code, Is.EqualTo("aula.unexpected_response"));
    }
}
