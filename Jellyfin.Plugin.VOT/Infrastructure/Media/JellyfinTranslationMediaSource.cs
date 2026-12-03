using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.VOT.Infrastructure.Media;

/// <summary>
/// Reads audio stream metadata from Jellyfin and extracts selected tracks with its configured FFmpeg encoder.
/// </summary>
public sealed class JellyfinTranslationMediaSource : ITranslationMediaSource
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly IMediaEncoder _mediaEncoder;

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinTranslationMediaSource"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to library items.</param>
    /// <param name="mediaSourceManager">Provides media stream metadata.</param>
    /// <param name="mediaEncoder">Provides Jellyfin's configured FFmpeg executable.</param>
    public JellyfinTranslationMediaSource(ILibraryManager libraryManager, IMediaSourceManager mediaSourceManager, IMediaEncoder mediaEncoder)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _mediaSourceManager = mediaSourceManager ?? throw new ArgumentNullException(nameof(mediaSourceManager));
        _mediaEncoder = mediaEncoder ?? throw new ArgumentNullException(nameof(mediaEncoder));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<MediaAudioTrack>> GetAudioTracksAsync(Guid itemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = _libraryManager.GetItemById(itemId);

        IReadOnlyList<MediaAudioTrack> tracks = _mediaSourceManager.GetMediaStreams(itemId)
            .Where(stream => stream.Type == MediaStreamType.Audio)
            .Select(stream => new MediaAudioTrack(stream.Index, stream.Language, stream.IsDefault))
            .ToArray();
        return Task.FromResult(tracks);
    }

    /// <inheritdoc />
    public Task<TimeSpan> GetMediaDurationAsync(Guid itemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var item = _libraryManager.GetItemById(itemId)
            ?? throw new FileNotFoundException($"Library item {itemId} was not found.");
        if (item.RunTimeTicks is not > 0)
        {
            throw new InvalidOperationException($"Library item {itemId} does not have a known positive duration.");
        }

        return Task.FromResult(TimeSpan.FromTicks(item.RunTimeTicks.Value));
    }

    /// <inheritdoc />
    public async Task<Stream> OpenAudioTrackAsync(Guid itemId, int trackIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var item = _libraryManager.GetItemById(itemId) ?? throw new FileNotFoundException($"Library item {itemId} was not found.");
        var audioTrack = _mediaSourceManager.GetMediaStreams(itemId)
            .FirstOrDefault(stream => stream.Type == MediaStreamType.Audio && stream.Index == trackIndex);
        if (audioTrack is null)
        {
            throw new ArgumentOutOfRangeException(nameof(trackIndex), trackIndex, "The requested audio track was not found for this item.");
        }

        var inputPath = audioTrack.IsExternal ? audioTrack.Path : item.Path;
        if (string.IsNullOrWhiteSpace(inputPath) || !Path.IsPathFullyQualified(inputPath) || !File.Exists(inputPath))
        {
            throw new NotSupportedException("Audio extraction requires an accessible local media file.");
        }

        var outputPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-{Guid.NewGuid():N}.wav");
        var extracted = false;
        try
        {
            await ExtractAudioAsync(inputPath, trackIndex, audioTrack.IsExternal, outputPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var audioStream = new FileStream(
                outputPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            extracted = true;
            return audioStream;
        }
        finally
        {
            if (!extracted)
            {
                File.Delete(outputPath);
            }
        }
    }

    private async Task ExtractAudioAsync(
        string inputPath,
        int trackIndex,
        bool isExternal,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _mediaEncoder.EncoderPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-nostdin");
        startInfo.ArgumentList.Add("-hide_banner");
        startInfo.ArgumentList.Add("-loglevel");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(inputPath);
        startInfo.ArgumentList.Add("-map");
        startInfo.ArgumentList.Add(isExternal ? "0:a:0" : $"0:{trackIndex}");
        startInfo.ArgumentList.Add("-vn");
        startInfo.ArgumentList.Add("-sn");
        startInfo.ArgumentList.Add("-dn");
        startInfo.ArgumentList.Add("-c:a");
        startInfo.ArgumentList.Add("pcm_s16le");
        startInfo.ArgumentList.Add("-ar");
        startInfo.ArgumentList.Add("16000");
        startInfo.ArgumentList.Add("-ac");
        startInfo.ArgumentList.Add("1");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("wav");
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add(outputPath);

        using var process = new Process();
        process.StartInfo = startInfo;
        if (!process.Start())
        {
            throw new InvalidOperationException("Jellyfin's FFmpeg process could not be started.");
        }

        var standardErrorTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            _ = await standardErrorTask.ConfigureAwait(false);
            throw;
        }

        _ = await standardErrorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Jellyfin's FFmpeg process failed to extract the audio track (exit code {process.ExitCode}).");
        }
    }
}
