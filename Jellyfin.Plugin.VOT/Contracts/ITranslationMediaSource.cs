using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Media;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Provides audio-track metadata and audio streams for library items.
/// </summary>
public interface ITranslationMediaSource
{
    /// <summary>
    /// Gets the audio tracks available for a media library item.
    /// </summary>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The audio tracks in the order reported by Jellyfin.</returns>
    Task<IReadOnlyList<MediaAudioTrack>> GetAudioTracksAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the duration of a media library item.
    /// </summary>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The media duration.</returns>
    Task<TimeSpan> GetMediaDurationAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>
    /// Opens an audio-only stream for a track in a media library item.
    /// </summary>
    /// <remarks>The caller owns and must dispose the returned stream.</remarks>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="trackIndex">The stream index of the audio track.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The audio stream.</returns>
    Task<Stream> OpenAudioTrackAsync(Guid itemId, int trackIndex, CancellationToken cancellationToken);
}
