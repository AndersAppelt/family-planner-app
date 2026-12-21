using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Family.Runner.Tests;

/// <summary>The real texts from a screen's .resx files, as the host's AddLocalization gives them to the screen.</summary>
internal static class Texts
{
    private static readonly ResourceManagerStringLocalizerFactory Factory =
        new(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);

    internal static IStringLocalizer Of<TScreen>() => Factory.Create(typeof(TScreen));
}
