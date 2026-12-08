using System;
using System.Globalization;

namespace Jellyfin.Plugin.VOT.Application;

internal static class TranslationLanguageMatcher
{
    public static bool Matches(string? mediaLanguage, string requestedLanguage)
    {
        if (string.IsNullOrWhiteSpace(mediaLanguage))
        {
            return false;
        }

        return string.Equals(Normalize(mediaLanguage), Normalize(requestedLanguage), StringComparison.OrdinalIgnoreCase);
    }

    public static bool LanguagesMatch(string firstLanguage, string secondLanguage)
    {
        return string.Equals(Normalize(firstLanguage), Normalize(secondLanguage), StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string language)
    {
        var languageSubtag = language.Trim().Replace('_', '-').Split('-', 2)[0];
        try
        {
            return CultureInfo.GetCultureInfo(languageSubtag).ThreeLetterISOLanguageName;
        }
        catch (CultureNotFoundException)
        {
            return languageSubtag;
        }
    }
}
