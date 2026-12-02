namespace Jellyfin.Plugin.VOT.Domain.Jobs;

/// <summary>
/// Describes what initiated a translation request.
/// </summary>
public enum TranslationTrigger
{
    /// <summary>
    /// The media item was added to the library.
    /// </summary>
    LibraryAdded,

    /// <summary>
    /// A user requested the translation.
    /// </summary>
    UserRequested
}
