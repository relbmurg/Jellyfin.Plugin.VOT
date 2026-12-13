using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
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
        LibraryScopes = [];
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

    /// <summary>
    /// Gets or sets translation directory scopes for individual Jellyfin libraries.
    /// </summary>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Jellyfin configuration serialization requires a settable collection.")]
    public Collection<LibraryTranslationScope> LibraryScopes { get; set; }
}
