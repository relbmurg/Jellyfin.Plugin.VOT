using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.VOT.Configuration;

/// <summary>
/// Defines directories enabled for translation within a Jellyfin library.
/// </summary>
public sealed class LibraryTranslationScope
{
    /// <summary>
    /// Gets or sets the Jellyfin library identifier.
    /// </summary>
    public string LibraryId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the directories enabled for translation.
    /// </summary>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Jellyfin configuration serialization requires a settable collection.")]
    public Collection<string> AllowedDirectories { get; set; } = [];
}
