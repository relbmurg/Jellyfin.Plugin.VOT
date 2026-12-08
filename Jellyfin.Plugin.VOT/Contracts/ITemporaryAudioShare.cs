using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Temporarily shares source audio while a callback processes its download URL.
/// </summary>
public interface ITemporaryAudioShare
{
    /// <summary>
    /// Processes audio through a temporary share and returns the translated audio.
    /// </summary>
    /// <param name="audio">The source audio stream.</param>
    /// <param name="processSharedAudioAsync">Processes the temporary public URL.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The translated audio stream.</returns>
    Task<Stream> ProcessWithTemporaryShareAsync(
        Stream audio,
        Func<Uri, CancellationToken, Task<Stream>> processSharedAudioAsync,
        CancellationToken cancellationToken);
}
