using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Publishes translated audio and optional subtitles beside a media library item.
/// </summary>
public interface IExternalTranslationPublisher
{
    /// <summary>
    /// Saves translated audio and optional subtitles as external sidecar files in the target language.
    /// </summary>
    /// <remarks>
    /// Implementations must not modify the original media file, must avoid exposing partial
    /// output as a completed track, and must not dispose <paramref name="translatedAudio"/>.
    /// </remarks>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="targetLanguage">The language of the translated audio.</param>
    /// <param name="translatedAudio">The translated audio stream.</param>
    /// <param name="translatedSubtitles">The translated subtitle stream, if available.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task PublishAsync(
        Guid itemId,
        string targetLanguage,
        Stream translatedAudio,
        Stream? translatedSubtitles,
        CancellationToken cancellationToken);
}
