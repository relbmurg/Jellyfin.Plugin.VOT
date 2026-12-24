using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Jobs;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Performs the translation work for a claimed job.
/// </summary>
public interface ITranslationJobHandler
{
    /// <summary>
    /// Translates the requested media and publishes its external audio track.
    /// </summary>
    /// <remarks>
    /// Implementations must not modify the original media file and must observe cancellation.
    /// </remarks>
    /// <param name="job">The claimed translation job.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task ExecuteAsync(TranslationJob job, CancellationToken cancellationToken);
}
