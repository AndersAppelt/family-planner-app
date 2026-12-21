using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Resources;
using Family.Components;
using Family.Host;
using Family.Runner.Web;

namespace Family.Runner.Tests;

/// <summary>Every English text of the screens has a Danish one (docs/features/ui-translations.md).</summary>
[TestFixture]
public sealed class TranslationTests
{
    // The host's own screens, the shared ones in Family.Components and the Today blocks' texts in Family.Host.
    private static readonly Assembly[] Screens = [typeof(Today).Assembly, typeof(Connections).Assembly, typeof(AppSync).Assembly];

    private static IEnumerable<TestCaseData> ResourceFiles() =>
        Screens.SelectMany(assembly => assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(".resources", StringComparison.Ordinal))
            .Select(name => new TestCaseData(assembly, name[..^".resources".Length]).SetArgDisplayNames(name[..^".resources".Length])));

    [TestCase(typeof(Today))]
    [TestCase(typeof(Connections))]
    public void TheScreensHaveResourceFiles(Type screen) =>
        Assert.That(screen.Assembly.GetManifestResourceNames(), Does.Contain($"{screen.FullName}.resources"));

    [TestCaseSource(nameof(ResourceFiles))]
    public void EveryEnglishTextHasADanishOne(Assembly assembly, string baseName)
    {
        ResourceManager resources = new(baseName, assembly);

        Assert.That(Keys(resources, "da"), Is.EquivalentTo(Keys(resources, "")));
    }

    // Only the file of that language, not the English it falls back to.
    private static string[] Keys(ResourceManager resources, string language) =>
        [.. (resources.GetResourceSet(CultureInfo.GetCultureInfo(language), createIfNotExists: true, tryParents: false)
            ?? throw new AssertionException($"No {language} resources for {resources.BaseName}."))
            .Cast<DictionaryEntry>().Select(entry => (string)entry.Key)];
}
