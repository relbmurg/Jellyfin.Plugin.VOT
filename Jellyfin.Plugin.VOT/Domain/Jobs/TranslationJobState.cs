namespace Jellyfin.Plugin.VOT.Domain.Jobs;

/// <summary>
/// Describes the current state of a translation job.
/// </summary>
public enum TranslationJobState
{
    /// <summary>
    /// The job is waiting to be processed.
    /// </summary>
    Queued,

    /// <summary>
    /// The translation is being processed.
    /// </summary>
    Processing,

    /// <summary>
    /// The translation completed successfully.
    /// </summary>
    Completed,

    /// <summary>
    /// The translation failed.
    /// </summary>
    Failed,

    /// <summary>
    /// The job was cancelled.
    /// </summary>
    Cancelled
}
