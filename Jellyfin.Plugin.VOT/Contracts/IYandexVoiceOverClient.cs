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
    /// Translates audio and returns the generated voice-over audio stream.
    /// </summary>
    /// <remarks>
    /// The caller retains ownership of <paramref name="sourceAudio"/> and owns the returned stream.
    /// Implementations must not modify the source stream and must observe cancellation.
    /// </remarks>
    /// <param name="sourceAudio">The source audio stream.</param>
    /// <param name="sourceLanguage">The source language code.</param>
    /// <param name="targetLanguage">The target language code.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The generated voice-over audio stream.</returns>
    Task<Stream> TranslateAsync(
        Stream sourceAudio,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken);
}
