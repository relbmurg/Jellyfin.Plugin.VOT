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
        SourceLanguage = "en";
        TargetLanguage = "ru";
        OriginalAudioVolumeDuringTranslationPercent = 20;
    }

    /// <summary>
    /// Gets or sets the default source language used for translation requests.
    /// </summary>
    public string SourceLanguage { get; set; }

    /// <summary>
    /// Gets or sets the target language used for translation requests.
    /// </summary>
    public string TargetLanguage { get; set; }

    /// <summary>
    /// Gets or sets the original-audio volume, as a percentage, while translated speech is active.
    /// </summary>
    public int OriginalAudioVolumeDuringTranslationPercent { get; set; }
}
