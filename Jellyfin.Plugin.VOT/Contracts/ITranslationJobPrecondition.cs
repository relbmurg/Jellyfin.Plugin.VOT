using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Validates current requirements before a translation job is queued or processed.
/// </summary>
public interface ITranslationJobPrecondition
{
    /// <summary>
    /// Ensures Google Drive is authorized and the media item is within a currently enabled directory.
    /// </summary>
    /// <param name="itemId">The media item identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task EnsureCanProcessAsync(Guid itemId, CancellationToken cancellationToken);
}
