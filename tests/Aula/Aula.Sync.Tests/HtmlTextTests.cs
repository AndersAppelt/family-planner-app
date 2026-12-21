namespace Aula.Sync.Tests;

[TestFixture]
public class HtmlTextTests
{
    [TestCase("<div>Test: Husk madpakke i morgen.</div>", "Test: Husk madpakke i morgen.")]
    [TestCase("<div>Første linje<br>Anden linje<br/></div><div>Tredje</div>", "Første linje\nAnden linje\nTredje")]
    [TestCase("<p><strong>Tur</strong> på <span style=\"color:red\">fredag</span></p>", "Tur på fredag")]
    [TestCase("<p>Gr&oslash;n&nbsp;&amp; bl&aring;&nbsp;&nbsp;tr&aelig;</p>", "Grøn & blå træ")]
    [TestCase("<p>Se <a href=\"https://example.com/form\">tilmelding</a></p>", "Se tilmelding")]
    public void ToText_KeepsTheTextAndDropsTheTags(string html, string text) =>
        Assert.That(HtmlText.ToText(html), Is.EqualTo(text));

    [Test]
    public void ToText_SeparatesTableCellsAndRows() =>
        Assert.That(HtmlText.ToText(
                "<table><tbody><tr><td>Mandag</td><td>Svømning</td></tr><tr><td>Tirsdag</td><td>Idræt</td></tr></tbody></table>"),
            Is.EqualTo("Mandag | Svømning\nTirsdag | Idræt"));

    [Test]
    public void ToText_StartsListItemsWithADash() =>
        Assert.That(HtmlText.ToText("<p>Husk:</p><ul><li>Madpakke</li><li>Regntøj</li></ul>"),
            Is.EqualTo("Husk:\n\n- Madpakke\n- Regntøj"));

    [Test]
    public void ToText_KeepsAtMostOneBlankLine() =>
        Assert.That(HtmlText.ToText("<div>A</div><div><br></div><div><br></div><div><br></div><div>B</div>"),
            Is.EqualTo("A\n\nB"));
}
