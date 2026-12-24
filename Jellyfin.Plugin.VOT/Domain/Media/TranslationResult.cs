using System;
using System.IO;

namespace Jellyfin.Plugin.VOT.Domain.Media;

/// <summary>
/// Contains Yandex's translated audio and optional translated subtitles.
/// </summary>
/// <param name="audio">The translated audio stream.</param>
/// <param name="subtitles">The translated subtitle stream, if available.</param>
public sealed class TranslationResult(Stream audio, Stream? subtitles) : IDisposable
{
    /// <summary>
    /// Gets the translated audio stream.
    /// </summary>
    public Stream Audio { get; } = audio ?? throw new ArgumentNullException(nameof(audio));

    /// <summary>
    /// Gets the translated subtitle stream, if Yandex returned subtitles.
    /// </summary>
    public Stream? Subtitles { get; } = subtitles;

    /// <inheritdoc />
    public void Dispose()
    {
        Audio.Dispose();
        if (Subtitles is not null && !ReferenceEquals(Audio, Subtitles))
        {
            Subtitles.Dispose();
        }
    }
}
