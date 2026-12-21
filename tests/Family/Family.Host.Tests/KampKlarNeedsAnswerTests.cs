using Family.Core;
using KampKlar.Sync;
using Microsoft.Data.Sqlite;

namespace Family.Host.Tests;

[TestFixture, SetCulture("en"), SetUICulture("en")]
public sealed class KampKlarNeedsAnswerTests
{
    private static readonly ConnectorStatus[] Ready = [new("KampKlar", ConnectorState.Ready, "Synced.")];

    [Test]
    public void AnUnansweredActivityThatCanStillBeAnsweredBecomesAProposalToSignUpOrOff()
    {
        Block block = KampKlarNeedsAnswer.From(Ready, [Activity()]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block with { Actions = null }, Is.EqualTo(
                new Block(KampKlarNeedsAnswer.Workflow, "kampklar:42:Alex", BlockType.Proposal, BlockState.Open, "Training",
                    "Alex hasn't answered yet. Meet at 16:45, Pitch 2.", new DateTimeOffset(2026, 12, 18, 17, 0, 0, TimeSpan.FromHours(1)))));
            Assert.That(block.Actions, Is.EqualTo(new[]
            {
                new BlockAction("Sign up", "kampklar_sign_up", "{\"activityId\":42}"),
                new BlockAction("Sign off", "kampklar_sign_off", "{\"activityId\":42,\"comment\":\"\"}"),
            }));
        });
    }

    [Test, SetCulture("da"), SetUICulture("da")]
    public void TheProposalIsWrittenInTheFamilysLanguage()
    {
        Block block = KampKlarNeedsAnswer.From(Ready, [Activity()]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(block.Text, Is.EqualTo("Alex har ikke svaret endnu. Mødetid 16:45, Pitch 2."));
            Assert.That(block.Actions!.Select(action => action.Label), Is.EqualTo(new[] { "Tilmeld", "Frameld" }));
        });
    }

    [TestCase("Til rådighed", "Sign up")]
    [TestCase("Frameld", "Sign off")]
    public void ItOffersOnlyTheRepliesKampKlarDoes(string replies, string label)
    {
        Block block = KampKlarNeedsAnswer.From(Ready, [Activity() with { Replies = replies }]).Single();

        Assert.That(block.Actions!.Select(action => action.Label), Is.EqualTo(new[] { label }));
    }

    [TestCase("Tilmeldt", "Frameld", false, TestName = "Answered")]
    [TestCase("Ikke svaret", "", false, TestName = "No replies offered")]
    [TestCase("Ikke svaret", "Tilmeld", true, TestName = "Removed from the list")]
    public void OtherActivitiesLeaveNoItem(string status, string replies, bool removed)
    {
        StoredActivity activity = Activity() with
        {
            MyStatus = status,
            Replies = replies,
            RemovedAt = removed ? new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero) : null,
        };

        Assert.That(KampKlarNeedsAnswer.From(Ready, [activity]), Is.Empty);
    }

    [Test]
    public void KampKlarTurnedOffLeavesNoItems() =>
        Assert.That(KampKlarNeedsAnswer.From([new("KampKlar", ConnectorState.Off, "Turned off.")], [Activity()]), Is.Empty);

    [TestCase("16:45", null, " Meet at 16:45.")]
    [TestCase(null, "Pitch 2", " Meet at Pitch 2.")]
    [TestCase(null, null, "")]
    public void TheTextSaysWhereToMeetWhenKampKlarDoes(string? time, string? place, string expected)
    {
        Block block = KampKlarNeedsAnswer.From(Ready, [Activity() with { MeetingTime = time, MeetingPlace = place }]).Single();

        Assert.That(block.Text, Is.EqualTo($"Alex hasn't answered yet.{expected}"));
    }

    [Test]
    public void AnActivityWithoutATimeIsAtTheStartOfItsDay()
    {
        Block block = KampKlarNeedsAnswer.From(Ready, [Activity() with { Start = null }]).Single();

        Assert.That(block.At, Is.EqualTo(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(1))));
    }

    [Test]
    public void WritingWithoutKampKlarDataClosesNothing()
    {
        string folder = Directory.CreateTempSubdirectory("needs-answer-tests").FullName;
        try
        {
            int closed = KampKlarNeedsAnswer.Write(Path.Combine(folder, "family.db"), Ready, TimeProvider.System) switch
            {
                int count => count,
                Error error => throw new AssertionException(error.Message),
            };

            Assert.That(closed, Is.Zero);
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // pooled connections keep the file open
            Directory.Delete(folder, recursive: true);
        }
    }

    private static StoredActivity Activity() =>
        new("Alex", 42, "Training", "Træning", "2026-12-18", "17:00", "18:30", "16:45", "Pitch 2", null, "Ikke svaret", null,
            "Tilmeld, Frameld", "", null);
}
