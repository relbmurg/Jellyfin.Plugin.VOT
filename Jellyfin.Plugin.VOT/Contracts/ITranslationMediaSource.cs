using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Media;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Provides audio-track metadata and lightweight video copies for library items.
/// </summary>
public interface ITranslationMediaSource
{
    /// <summary>
    /// Gets the audio tracks available for a media library item.
    /// </summary>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The audio tracks in Jellyfin's order, with indices scoped to the audio-track list.</returns>
    Task<IReadOnlyList<MediaAudioTrack>> GetAudioTracksAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a lightweight MP4 containing the selected audio track and a black video stream.
    /// </summary>
    /// <remarks>The caller owns and must dispose the returned stream.</remarks>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="trackIndex">The zero-based audio-track index returned by <see cref="GetAudioTracksAsync"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The lightweight video stream.</returns>
    Task<Stream> OpenLightweightVideoCopyAsync(Guid itemId, int trackIndex, CancellationToken cancellationToken);

    /// <summary>
    /// Mixes the translated audio with the selected original-audio track.
    /// </summary>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="trackIndex">The zero-based audio-track index returned by <see cref="GetAudioTracksAsync"/>.</param>
    /// <param name="translatedAudio">The translated-audio stream.</param>
    /// <param name="originalVolumeDuringTranslationPercent">The original-audio volume percentage while translated speech is active.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A readable Matroska stream containing mixed E-AC-3 audio.</returns>
    Task<Stream> MixTranslatedAudioAsync(
        Guid itemId,
        int trackIndex,
        Stream translatedAudio,
        int originalVolumeDuringTranslationPercent,
        CancellationToken cancellationToken);
}
