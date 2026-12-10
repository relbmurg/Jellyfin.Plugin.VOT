using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Media;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Provides translated voice-over media using Yandex.
/// </summary>
public interface IYandexVoiceOverClient
{
    /// <summary>
    /// Translates video at a temporary public URL and returns generated audio and optional subtitles.
    /// </summary>
    /// <remarks>
    /// The caller owns the returned stream. Implementations must observe cancellation.
    /// The URL is temporary and becomes inaccessible when the call completes.
    /// </remarks>
    /// <param name="sourceVideoUrl">The temporary source video URL.</param>
    /// <param name="mediaDuration">The duration of the source media.</param>
    /// <param name="sourceLanguage">The source language code.</param>
    /// <param name="targetLanguage">The target language code.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The generated voice-over media.</returns>
    Task<TranslationResult> TranslateAsync(
        Uri sourceVideoUrl,
        TimeSpan mediaDuration,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken);
}
