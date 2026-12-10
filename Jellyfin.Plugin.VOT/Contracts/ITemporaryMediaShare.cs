using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Media;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Temporarily shares source media while a callback processes its download URL.
/// </summary>
public interface ITemporaryMediaShare
{
    /// <summary>
    /// Processes media through a temporary share and returns the translated media.
    /// </summary>
    /// <param name="media">The source media stream.</param>
    /// <param name="processSharedMediaAsync">Processes the temporary public URL.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The translated media artifacts.</returns>
    Task<TranslationResult> ProcessWithTemporaryShareAsync(
        Stream media,
        Func<Uri, CancellationToken, Task<TranslationResult>> processSharedMediaAsync,
        CancellationToken cancellationToken);
}
