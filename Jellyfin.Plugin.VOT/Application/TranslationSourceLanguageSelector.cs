using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.VOT.Domain.Media;

namespace Jellyfin.Plugin.VOT.Application;

internal static class TranslationSourceLanguageSelector
{
    public static bool IsSupportedSelection(string? language)
    {
        return !string.IsNullOrWhiteSpace(language)
            && (IsAutomatic(language)
                || TranslationLanguages.SupportedSourceLanguages.Any(supportedLanguage => TranslationLanguageMatcher.LanguagesMatch(language, supportedLanguage)));
    }

    public static MediaAudioTrack? SelectTrack(IReadOnlyList<MediaAudioTrack> tracks, string requestedLanguage)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedLanguage);

        if (IsAutomatic(requestedLanguage))
        {
            return tracks.FirstOrDefault(track => track.IsDefault && IsSupportedTrackLanguage(track.Language))
                ?? tracks.FirstOrDefault(track => IsSupportedTrackLanguage(track.Language));
        }

        return tracks.FirstOrDefault(track => track.IsDefault && TranslationLanguageMatcher.Matches(track.Language, requestedLanguage))
            ?? tracks.FirstOrDefault(track => TranslationLanguageMatcher.Matches(track.Language, requestedLanguage));
    }

    public static string GetYandexLanguage(MediaAudioTrack selectedTrack, string requestedLanguage)
    {
        ArgumentNullException.ThrowIfNull(selectedTrack);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedLanguage);

        return IsAutomatic(requestedLanguage)
            ? selectedTrack.Language ?? throw new InvalidOperationException("The selected source track does not specify a language.")
            : requestedLanguage;
    }

    private static bool IsAutomatic(string language)
    {
        return string.Equals(language.Trim(), TranslationLanguages.Automatic, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSupportedTrackLanguage(string? language)
    {
        return !string.IsNullOrWhiteSpace(language)
            && TranslationLanguages.SupportedSourceLanguages.Any(supportedLanguage => TranslationLanguageMatcher.LanguagesMatch(language, supportedLanguage));
    }
}
