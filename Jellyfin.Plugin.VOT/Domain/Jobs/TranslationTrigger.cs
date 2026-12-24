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
    /// A scheduled scan found an untranslated video.
    /// </summary>
    LibraryScan,

    /// <summary>
    /// A user requested the translation.
    /// </summary>
    UserRequested
}
