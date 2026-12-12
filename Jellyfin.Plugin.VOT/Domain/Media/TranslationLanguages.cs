using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.VOT.Domain.Media;

/// <summary>
/// ISO language codes used by translation configuration and Yandex requests.
/// </summary>
internal static class TranslationLanguages
{
    public const string Automatic = "auto";

    public const string English = "en";

    public const string Spanish = "es";

    public const string Italian = "it";

    public const string Chinese = "zh";

    public const string Korean = "ko";

    public const string German = "de";

    public const string French = "fr";

    public const string Japanese = "ja";

    public const string Russian = "ru";

    public static IReadOnlyList<string> SupportedSourceLanguages { get; } = Array.AsReadOnly(
    [
        English,
        Spanish,
        Italian,
        Chinese,
        Korean,
        German,
        French,
        Japanese
    ]);
}
