using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.VOT.Configuration;

/// <summary>
/// Plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PluginConfiguration"/> class.
    /// </summary>
    public PluginConfiguration()
    {
        SourceLanguage = TranslationLanguages.Automatic;
        OriginalAudioVolumeDuringTranslationPercent = 20;
    }

    /// <summary>
    /// Gets or sets the default source language used for translation requests.
    /// </summary>
    public string SourceLanguage { get; set; }

    /// <summary>
    /// Gets the fixed Russian target language used for translation requests.
    /// </summary>
    public string TargetLanguage => TranslationLanguages.Russian;

    /// <summary>
    /// Gets or sets the original-audio volume, as a percentage, while translated speech is active.
    /// </summary>
    public int OriginalAudioVolumeDuringTranslationPercent { get; set; }
}
