using ModelContextProtocol.Protocol;

namespace Family.Workflows.Tests;

[TestFixture]
public sealed class FamilyNotesTests
{
    private string _folder = null!;
    private string _path = null!;
    private FamilyNotes _notes = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("family-notes-tests").FullName;
        _path = Path.Combine(_folder, "data", FamilyNotes.FileName);
        _notes = new FamilyNotes(_path, new FixedTime(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void ListNotes_NoFile_SaysThereAreNone() =>
        Assert.That(Text(_notes.ListNotes()), Is.EqualTo("The family has no notes yet."));

    [Test]
    public void Remember_ThenList_ShowsTheNotesNumberedWithTheirDate()
    {
        Assert.That(Text(_notes.Remember("The red suitcase goes to one student a week.")),
            Is.EqualTo("Remembered note 1: The red suitcase goes to one student a week."));
        _ = _notes.Remember("  Swimming is\nevery other week. "); // the answer is checked above

        Assert.Multiple(() =>
        {
            Assert.That(Text(_notes.ListNotes()), Does.EndWith(
                "\n1. 2026-12-09: The red suitcase goes to one student a week.\n2. 2026-12-09: Swimming is every other week."));
            Assert.That(File.ReadAllLines(_path), Is.EqualTo(new[] { "# Family notes", "",
                "- 2026-12-09: The red suitcase goes to one student a week.", "- 2026-12-09: Swimming is every other week." }));
        });
    }

    [Test]
    public void Remember_EmptyNote_IsAnErrorAndWritesNothing()
    {
        CallToolResult result = _notes.Remember(" \n ");

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.StartWith("family.empty_note"));
            Assert.That(File.Exists(_path), Is.False);
        });
    }

    // The family may edit the file by hand; lines that aren't notes stay where they are.
    [Test]
    public void Forget_RemovesOnlyThatNoteAndKeepsOtherLines()
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(_path)!); // returns the folder
        File.WriteAllLines(_path, ["# Family notes", "- First", "Written by hand.", "- Second", "- Third"]);

        Assert.Multiple(() =>
        {
            Assert.That(Text(_notes.Forget(2)), Is.EqualTo("Forgot note 2: Second"));
            Assert.That(File.ReadAllLines(_path), Is.EqualTo(new[] { "# Family notes", "- First", "Written by hand.", "- Third" }));
        });
    }

    [TestCase(0)]
    [TestCase(2)]
    public void Forget_UnknownNumber_IsAnErrorAndKeepsTheNotes(int number)
    {
        _ = _notes.Remember("Keep me."); // the answer is checked in another test

        CallToolResult result = _notes.Forget(number);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.StartWith("family.unknown_note"));
            Assert.That(Text(_notes.ListNotes()), Does.EndWith("1. 2026-12-09: Keep me."));
        });
    }

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
