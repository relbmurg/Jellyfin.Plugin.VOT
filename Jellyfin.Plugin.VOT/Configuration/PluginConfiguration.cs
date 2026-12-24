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
        TemporaryStorageProvider = TemporaryStorageProviders.GoogleDrive;
        LibraryScopes = [];
        TranslateWhenMediaAdded = true;
    }

    /// <summary>
    /// Gets or sets the cloud provider used for temporary translation media.
    /// </summary>
    public string TemporaryStorageProvider { get; set; }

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

    /// <summary>
    /// Gets or sets a value indicating whether to enqueue eligible videos when added to a library.
    /// </summary>
    public bool TranslateWhenMediaAdded { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to periodically scan enabled library directories for untranslated videos.
    /// </summary>
    public bool AutomaticallyScanLibrary { get; set; }
}
