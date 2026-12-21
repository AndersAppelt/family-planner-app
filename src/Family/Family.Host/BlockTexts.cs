using System.Globalization;
using System.Resources;

namespace Family.Host;

/// <summary>
/// The texts workflows write into their blocks, in the current UI culture: the family's language, which
/// <see cref="AppSync"/> sets before it runs them (docs/features/ui-translations.md).
/// </summary>
internal static class BlockTexts
{
    private static readonly ResourceManager Resources = new(typeof(BlockTexts));

    public static string Get(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Resources.GetString(key, CultureInfo.CurrentUICulture)
            ?? throw new InvalidOperationException($"BlockTexts has no text {key}."), arguments);
}
