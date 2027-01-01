using System.Globalization;
using System.Resources;

namespace KinakoShell;

internal static class Ui
{
    static readonly ResourceManager Strings = new("KinakoShell.Resources.Strings", typeof(Ui).Assembly);

    internal static string Get(string key, params object?[] args)
    {
        var text = Strings.GetString(key) ?? throw new MissingManifestResourceException(key);
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }

    internal static CultureInfo Resolve(string preference, CultureInfo system) =>
        CultureInfo.GetCultureInfo(preference is "en" or "ja" ? preference :
            system.TwoLetterISOLanguageName == "ja" ? "ja" : "en");
}
