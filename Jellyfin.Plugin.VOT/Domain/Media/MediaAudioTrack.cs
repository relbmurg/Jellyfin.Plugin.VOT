using System;

namespace Jellyfin.Plugin.VOT.Domain.Media;

/// <summary>
/// Describes an audio track available for a media library item.
/// </summary>
/// <param name="Index">The zero-based position of this track in the item's audio-track list.</param>
/// <param name="Language">The track language, if known.</param>
/// <param name="IsDefault">Whether Jellyfin marks the track as the default track.</param>
/// <param name="MediaDuration">The duration of the media item, if known.</param>
/// <param name="Channels">The number of audio channels, if known.</param>
/// <param name="ChannelLayout">The audio channel layout, if known.</param>
public sealed record MediaAudioTrack(
    int Index,
    string? Language,
    bool IsDefault,
    TimeSpan? MediaDuration = null,
    int? Channels = null,
    string? ChannelLayout = null);
