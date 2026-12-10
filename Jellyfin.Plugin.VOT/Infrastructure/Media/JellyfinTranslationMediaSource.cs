using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
/// Reads audio stream metadata from Jellyfin and creates lightweight video copies with its configured FFmpeg encoder.
/// </summary>
public sealed class JellyfinTranslationMediaSource : ITranslationMediaSource
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinTranslationMediaSource"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to library items.</param>
    /// <param name="mediaEncoder">Provides Jellyfin's configured FFmpeg executable.</param>
    public JellyfinTranslationMediaSource(ILibraryManager libraryManager, IMediaEncoder mediaEncoder)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _mediaEncoder = mediaEncoder ?? throw new ArgumentNullException(nameof(mediaEncoder));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<MediaAudioTrack>> GetAudioTracksAsync(Guid itemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var item = _libraryManager.GetItemById(itemId)
            ?? throw new FileNotFoundException($"Library item {itemId} was not found.");

        var mediaDuration = item.RunTimeTicks is > 0
            ? TimeSpan.FromTicks(item.RunTimeTicks.Value)
            : (TimeSpan?)null;

        IReadOnlyList<MediaAudioTrack> tracks = item.GetMediaStreams()
            .Where(stream => stream.Type == MediaStreamType.Audio)
            .Select(stream => new MediaAudioTrack(stream.Index, stream.Language, stream.IsDefault, mediaDuration))
            .ToArray();
        return Task.FromResult(tracks);
    }

    /// <inheritdoc />
    public async Task<Stream> OpenLightweightVideoCopyAsync(Guid itemId, int trackIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var item = _libraryManager.GetItemById(itemId) ?? throw new FileNotFoundException($"Library item {itemId} was not found.");
        var audioTrack = item.GetMediaStreams()
            .FirstOrDefault(stream => stream.Type == MediaStreamType.Audio && stream.Index == trackIndex);
        if (audioTrack is null)
        {
            throw new ArgumentOutOfRangeException(nameof(trackIndex), trackIndex, "The requested audio track was not found for this item.");
        }

        var inputPath = audioTrack.IsExternal ? audioTrack.Path : item.Path;
        if (string.IsNullOrWhiteSpace(inputPath) || !Path.IsPathFullyQualified(inputPath) || !File.Exists(inputPath))
        {
            throw new NotSupportedException("Lightweight video preparation requires an accessible local media file.");
        }

        if (item.RunTimeTicks is not > 0)
        {
            throw new InvalidOperationException("Lightweight video preparation requires a known positive media duration.");
        }

        var duration = TimeSpan.FromTicks(item.RunTimeTicks.Value);
        var outputPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-{Guid.NewGuid():N}.mp4");
        var prepared = false;
        try
        {
            await CreateLightweightVideoAsync(inputPath, trackIndex, audioTrack.IsExternal, duration, outputPath, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var audioStream = new FileStream(
                outputPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            prepared = true;
            return audioStream;
        }
        finally
        {
            if (!prepared)
            {
                File.Delete(outputPath);
            }
        }
    }

    private async Task CreateLightweightVideoAsync(
        string inputPath,
        int trackIndex,
        bool isExternal,
        TimeSpan duration,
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
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("lavfi");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add("color=c=black:s=256x144:r=1");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(inputPath);
        startInfo.ArgumentList.Add("-map");
        startInfo.ArgumentList.Add("0:v:0");
        startInfo.ArgumentList.Add("-map");
        startInfo.ArgumentList.Add(isExternal ? "1:a:0" : $"1:{trackIndex}");
        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add(duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-c:v");
        startInfo.ArgumentList.Add("libx264");
        startInfo.ArgumentList.Add("-preset");
        startInfo.ArgumentList.Add("veryfast");
        startInfo.ArgumentList.Add("-tune");
        startInfo.ArgumentList.Add("stillimage");
        startInfo.ArgumentList.Add("-crf");
        startInfo.ArgumentList.Add("40");
        startInfo.ArgumentList.Add("-pix_fmt");
        startInfo.ArgumentList.Add("yuv420p");
        startInfo.ArgumentList.Add("-c:a");
        startInfo.ArgumentList.Add("aac");
        startInfo.ArgumentList.Add("-b:a");
        startInfo.ArgumentList.Add("96k");
        startInfo.ArgumentList.Add("-ac");
        startInfo.ArgumentList.Add("2");
        startInfo.ArgumentList.Add("-map_metadata");
        startInfo.ArgumentList.Add("-1");
        startInfo.ArgumentList.Add("-movflags");
        startInfo.ArgumentList.Add("+faststart");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("mp4");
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
            throw new InvalidOperationException($"Jellyfin's FFmpeg process failed to create the lightweight video copy (exit code {process.ExitCode}).");
        }
    }
}
