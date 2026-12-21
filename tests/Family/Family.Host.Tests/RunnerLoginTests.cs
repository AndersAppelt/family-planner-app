using System.Runtime.Versioning;
using Family.Core;

namespace Family.Host.Tests;

// The fake runners are shell scripts.
[TestFixture]
[Platform(Exclude = "Win")]
[UnsupportedOSPlatform("windows")]
public sealed class RunnerLoginTests
{
    private string _folder = "";

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("runner-login").FullName;

    [TearDown]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task ReturnsTheRunnersDoneMessage()
    {
        string runner = Script("""echo "opening the browser"; echo "== Done. Logged in to $2." """);

        Result<string> result = await RunnerLogin.RunAsync(runner, "club", CancellationToken.None);

        Assert.That(Said(result), Is.EqualTo("Logged in to club."));
    }

    [Test]
    public async Task ReturnsTheRunnersErrorWhenItFails()
    {
        string runner = Script("""echo "opening the browser"; echo "club.login_failed: Closed the browser." >&2; exit 1""");

        Result<string> result = await RunnerLogin.RunAsync(runner, "club", CancellationToken.None);

        Assert.That(Said(result), Is.EqualTo("family.login_failed: club.login_failed: Closed the browser."));
    }

    [Test]
    public async Task StopsTheRunnerWhenCancelled()
    {
        string runner = Script("sleep 30");
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(200));

        Result<string> result = await RunnerLogin.RunAsync(runner, "club", cancel.Token);

        Assert.That(Said(result), Is.EqualTo("family.login_cancelled: The sign-in was cancelled."));
    }

    [Test]
    public async Task SaysWhenTheRunnerIsMissing()
    {
        Result<string> result = await RunnerLogin.RunAsync(Path.Combine(_folder, "missing"), "club", CancellationToken.None);

        Assert.That(Said(result), Does.StartWith("family.runner_missing: "));
    }

    private string Script(string body)
    {
        string path = Path.Combine(_folder, "family");
        File.WriteAllText(path, $"#!/bin/sh\n{body}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static string Said(Result<string> result) => result switch
    {
        string message => message,
        Error error => $"{error.Code}: {error.Message}",
    };
}
