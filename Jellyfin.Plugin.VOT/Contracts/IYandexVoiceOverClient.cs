using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Provides translated voice-over audio using Yandex.
/// </summary>
public interface IYandexVoiceOverClient
{
    /// <summary>
    /// Translates audio at a temporary public URL and returns the generated voice-over audio stream.
    /// </summary>
    /// <remarks>
    /// The caller owns the returned stream. Implementations must observe cancellation.
    /// The URL is temporary and becomes inaccessible when the call completes.
    /// </remarks>
    /// <param name="sourceAudioUrl">The temporary source audio URL.</param>
    /// <param name="mediaDuration">The duration of the source media.</param>
    /// <param name="sourceLanguage">The source language code.</param>
    /// <param name="targetLanguage">The target language code.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The generated voice-over audio stream.</returns>
    Task<Stream> TranslateAsync(
        Uri sourceAudioUrl,
        TimeSpan mediaDuration,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken);
}
