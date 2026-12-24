using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.VOT.Infrastructure.Media;

/// <summary>
/// Reads audio stream metadata from Jellyfin and creates lightweight video copies with its configured FFmpeg encoder.
/// </summary>
public sealed class JellyfinTranslationMediaSource : ITranslationMediaSource
{
    private const double SpeechIntervalMergeGapSeconds = 1;
    private const double SpeechVolumeFadeDurationSeconds = 0.5;

    private static readonly IReadOnlyDictionary<string, string[]> OutputChannelLayouts = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["mono"] = ["FC"],
        ["stereo"] = ["FL", "FR"],
        ["2.1"] = ["FL", "FR", "LFE"],
        ["3.0"] = ["FL", "FR", "FC"],
        ["3.0(back)"] = ["FL", "FR", "BC"],
        ["4.0"] = ["FL", "FR", "FC", "BC"],
        ["quad"] = ["FL", "FR", "BL", "BR"],
        ["quad(side)"] = ["FL", "FR", "SL", "SR"],
        ["5.0"] = ["FL", "FR", "FC", "BL", "BR"],
        ["5.0(side)"] = ["FL", "FR", "FC", "SL", "SR"],
        ["5.1"] = ["FL", "FR", "FC", "LFE", "BL", "BR"],
        ["5.1(side)"] = ["FL", "FR", "FC", "LFE", "SL", "SR"],
        ["6.1"] = ["FL", "FR", "FC", "LFE", "BC", "SL", "SR"],
        ["7.1"] = ["FL", "FR", "FC", "LFE", "BL", "BR", "SL", "SR"]
    };

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ILogger<JellyfinTranslationMediaSource> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinTranslationMediaSource"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to library items.</param>
    /// <param name="mediaEncoder">Provides Jellyfin's configured FFmpeg executable.</param>
    /// <param name="logger">Logs media preparation and mixing progress.</param>
    public JellyfinTranslationMediaSource(
        ILibraryManager libraryManager,
        IMediaEncoder mediaEncoder,
        ILogger<JellyfinTranslationMediaSource>? logger = null)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _mediaEncoder = mediaEncoder ?? throw new ArgumentNullException(nameof(mediaEncoder));
        _logger = logger ?? NullLogger<JellyfinTranslationMediaSource>.Instance;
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

        var audioStreams = item.GetMediaStreams()
            .Where(stream => stream.Type == MediaStreamType.Audio)
            .ToArray();
        IReadOnlyList<MediaAudioTrack> tracks = audioStreams
            .Select((stream, index) => new MediaAudioTrack(
                index,
                stream.Language,
                stream.IsDefault,
                mediaDuration,
                stream.Channels,
                stream.ChannelLayout))
            .ToArray();
        return Task.FromResult(tracks);
    }

    /// <inheritdoc />
    public async Task<Stream> OpenLightweightVideoCopyAsync(Guid itemId, int trackIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var item = _libraryManager.GetItemById(itemId) ?? throw new FileNotFoundException($"Library item {itemId} was not found.");
        var audioStreams = item.GetMediaStreams()
            .Where(stream => stream.Type == MediaStreamType.Audio)
            .ToArray();
        var (audioTrack, inputAudioIndex) = ResolveAudioTrack(audioStreams, trackIndex);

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
        _logger.LogInformation("Creating lightweight MP4 for item {ItemId}, audio track {TrackIndex}, duration {Duration}.", itemId, inputAudioIndex, duration);
        var prepared = false;
        try
        {
            await CreateLightweightVideoAsync(inputPath, inputAudioIndex, duration, outputPath, cancellationToken)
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
            _logger.LogInformation("Lightweight MP4 created for item {ItemId}, audio track {TrackIndex}.", itemId, inputAudioIndex);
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

    /// <inheritdoc />
    public async Task<Stream> MixTranslatedAudioAsync(
        Guid itemId,
        int trackIndex,
        Stream translatedAudio,
        int originalVolumeDuringTranslationPercent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(translatedAudio);
        if (!translatedAudio.CanRead)
        {
            throw new ArgumentException("The translated audio stream must be readable.", nameof(translatedAudio));
        }

        if (originalVolumeDuringTranslationPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(originalVolumeDuringTranslationPercent),
                originalVolumeDuringTranslationPercent,
                "The original-audio volume percentage must be between 0 and 100.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var item = _libraryManager.GetItemById(itemId)
            ?? throw new FileNotFoundException($"Library item {itemId} was not found.");
        var audioStreams = item.GetMediaStreams()
            .Where(stream => stream.Type == MediaStreamType.Audio)
            .ToArray();
        var (audioTrack, inputAudioIndex) = ResolveAudioTrack(audioStreams, trackIndex);

        var inputPath = audioTrack.IsExternal ? audioTrack.Path : item.Path;
        if (string.IsNullOrWhiteSpace(inputPath) || !Path.IsPathFullyQualified(inputPath) || !File.Exists(inputPath))
        {
            throw new NotSupportedException("Audio mixing requires an accessible local media file.");
        }

        if (item.RunTimeTicks is not > 0)
        {
            throw new InvalidOperationException("Audio mixing requires a known positive media duration.");
        }

        var duration = TimeSpan.FromTicks(item.RunTimeTicks.Value);
        var outputChannelLayout = GetOutputChannelLayout(audioTrack);
        var outputChannels = OutputChannelLayouts[outputChannelLayout].Length;
        var outputCodec = GetOutputAudioCodec(outputChannelLayout);
        var hasSupportedLayout = !string.IsNullOrWhiteSpace(audioTrack.ChannelLayout)
            && OutputChannelLayouts.TryGetValue(audioTrack.ChannelLayout.Trim(), out var knownLayoutChannels)
            && (audioTrack.Channels is null or <= 0 || audioTrack.Channels == knownLayoutChannels.Length);
        if (!hasSupportedLayout && (audioTrack.Channels is null or <= 0))
        {
            _logger.LogWarning(
                "Audio track {TrackIndex} for item {ItemId} has no supported channel metadata; using stereo output.",
                trackIndex,
                itemId);
        }

        if (audioTrack.Channels is > 8)
        {
            _logger.LogWarning(
                "Audio track {TrackIndex} for item {ItemId} has {ChannelCount} channels; the mix will be downmixed to the supported 7.1 output limit.",
                trackIndex,
                itemId,
                audioTrack.Channels.Value);
        }

        if (outputCodec == "aac")
        {
            _logger.LogWarning(
                "The bundled FFmpeg E-AC-3 encoder does not support channel layout {ChannelLayout}; using AAC to preserve the layout.",
                outputChannelLayout);
        }

        var translatedPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-translated-{Guid.NewGuid():N}.mp3");
        _logger.LogInformation(
            "Starting translated-audio mixing for item {ItemId}, audio track {TrackIndex}, layout {ChannelLayout}, original volume {VolumePercent}%.",
            itemId,
            trackIndex,
            outputChannelLayout,
            originalVolumeDuringTranslationPercent);
        var outputPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-mixed-{Guid.NewGuid():N}.mka");
        var prepared = false;
        try
        {
            await CopyStreamToFileAsync(translatedAudio, translatedPath, cancellationToken).ConfigureAwait(false);
            var speechIntervals = await DetectSpeechIntervalsAsync(translatedPath, duration, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Detected {IntervalCount} translated speech intervals for item {ItemId}.", speechIntervals.Count, itemId);
            await MixAudioAsync(
                    inputPath,
                    inputAudioIndex,
                    translatedPath,
                    outputPath,
                    duration,
                    speechIntervals,
                    originalVolumeDuringTranslationPercent,
                    outputChannelLayout,
                    outputCodec,
                    outputChannels,
                    cancellationToken)
                .ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            var mixedStream = new FileStream(
                outputPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            prepared = true;
            _logger.LogInformation("Translated and original audio mixing completed for item {ItemId}.", itemId);
            return mixedStream;
        }
        finally
        {
            if (File.Exists(translatedPath))
            {
                File.Delete(translatedPath);
            }

            if (!prepared && File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    private async Task CreateLightweightVideoAsync(
        string inputPath,
        int inputAudioIndex,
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
        startInfo.ArgumentList.Add($"1:a:{inputAudioIndex}");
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

        var standardError = await standardErrorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Jellyfin's FFmpeg process failed to create the lightweight video copy (exit code {process.ExitCode}): {standardError}");
        }
    }

    private static async Task CopyStreamToFileAsync(Stream source, string outputPath, CancellationToken cancellationToken)
    {
        var output = new FileStream(
            outputPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (output.ConfigureAwait(false))
        {
            await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            if (output.Length == 0)
            {
                throw new InvalidDataException("The translated audio stream is empty.");
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<(double Start, double End)>> DetectSpeechIntervalsAsync(
        string translatedPath,
        TimeSpan duration,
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
        startInfo.ArgumentList.Add("info");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(translatedPath);
        startInfo.ArgumentList.Add("-af");
        startInfo.ArgumentList.Add("silencedetect=noise=-35dB:d=0.25");
        startInfo.ArgumentList.Add("-vn");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("null");
        startInfo.ArgumentList.Add("-");

        using var process = new Process();
        process.StartInfo = startInfo;
        if (!process.Start())
        {
            throw new InvalidOperationException("Jellyfin's FFmpeg process could not be started for translated-speech detection.");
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

        var standardError = await standardErrorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Jellyfin's FFmpeg process failed to analyze the translated audio (exit code {process.ExitCode}): {standardError}");
        }

        var silenceRanges = ParseSilenceRanges(standardError);
        var mediaDuration = duration.TotalSeconds;
        if (silenceRanges.Count == 0)
        {
            return [(0, mediaDuration)];
        }

        var speechIntervals = new List<(double Start, double End)>();
        var cursor = 0d;
        foreach (var silenceRange in silenceRanges)
        {
            if (silenceRange.Start > cursor)
            {
                speechIntervals.Add((cursor, Math.Min(silenceRange.Start, mediaDuration)));
            }

            cursor = Math.Max(cursor, silenceRange.End);
        }

        if (cursor < mediaDuration)
        {
            speechIntervals.Add((cursor, mediaDuration));
        }

        return MergeSpeechIntervals(speechIntervals);
    }

    private static IReadOnlyList<(double Start, double End)> MergeSpeechIntervals(
        IReadOnlyList<(double Start, double End)> speechIntervals)
    {
        if (speechIntervals.Count < 2)
        {
            return speechIntervals;
        }

        var mergedIntervals = new List<(double Start, double End)>(speechIntervals.Count);
        var current = speechIntervals[0];
        for (var index = 1; index < speechIntervals.Count; index++)
        {
            var next = speechIntervals[index];
            if (next.Start - current.End < SpeechIntervalMergeGapSeconds)
            {
                current.End = Math.Max(current.End, next.End);
                continue;
            }

            mergedIntervals.Add(current);
            current = next;
        }

        mergedIntervals.Add(current);
        return mergedIntervals;
    }

    private static IReadOnlyList<(double Start, double End)> ParseSilenceRanges(string standardError)
    {
        var matches = Regex.Matches(
            standardError,
            @"silence_(start|end):\s*(-?\d+(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var ranges = new List<(double Start, double End)>();
        double? pendingStart = null;

        foreach (Match match in matches)
        {
            if (!double.TryParse(
                    match.Groups[2].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var timestamp))
            {
                continue;
            }

            if (match.Groups[1].Value.Equals("start", StringComparison.OrdinalIgnoreCase))
            {
                pendingStart = timestamp;
            }
            else if (pendingStart is not null)
            {
                var end = timestamp;
                if (end >= pendingStart.Value)
                {
                    ranges.Add((pendingStart.Value, end));
                }

                pendingStart = null;
            }
        }

        return ranges;
    }

    private async Task MixAudioAsync(
        string inputPath,
        int inputAudioIndex,
        string translatedPath,
        string outputPath,
        TimeSpan duration,
        IReadOnlyList<(double Start, double End)> speechIntervals,
        int originalVolumeDuringTranslationPercent,
        string outputChannelLayout,
        string outputCodec,
        int outputChannels,
        CancellationToken cancellationToken)
    {
        var filterPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-filter-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(
                    filterPath,
                    BuildMixFilter(inputAudioIndex, speechIntervals, originalVolumeDuringTranslationPercent, outputChannelLayout),
                    cancellationToken)
                .ConfigureAwait(false);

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
            startInfo.ArgumentList.Add("-i");
            startInfo.ArgumentList.Add(translatedPath);
            startInfo.ArgumentList.Add("-filter_complex_script");
            startInfo.ArgumentList.Add(filterPath);
            startInfo.ArgumentList.Add("-t");
            startInfo.ArgumentList.Add(duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("-map");
            startInfo.ArgumentList.Add("[aout]");
            startInfo.ArgumentList.Add("-vn");
            startInfo.ArgumentList.Add("-c:a");
            startInfo.ArgumentList.Add(outputCodec);
            startInfo.ArgumentList.Add("-b:a");
            startInfo.ArgumentList.Add(GetOutputBitrate(outputCodec, outputChannels));
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add("matroska");
            startInfo.ArgumentList.Add("-y");
            startInfo.ArgumentList.Add(outputPath);

            using var process = new Process();
            process.StartInfo = startInfo;
            if (!process.Start())
            {
                throw new InvalidOperationException("Jellyfin's FFmpeg process could not be started for audio mixing.");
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

            var standardError = await standardErrorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Jellyfin's FFmpeg process failed to mix the original and translated audio (exit code {process.ExitCode}): {standardError}");
            }
        }
        finally
        {
            if (File.Exists(filterPath))
            {
                File.Delete(filterPath);
            }
        }
    }

    private static string BuildMixFilter(
        int inputAudioIndex,
        IReadOnlyList<(double Start, double End)> speechIntervals,
        int originalVolumeDuringTranslationPercent,
        string outputChannelLayout)
    {
        var originalInput = $"0:a:{inputAudioIndex}";
        var duckingVolume = (originalVolumeDuringTranslationPercent / 100d).ToString("0.###", CultureInfo.InvariantCulture);
        var volumeCommands = new List<string>(speechIntervals.Count * 4);
        var lastEnd = double.NegativeInfinity;
        foreach (var interval in speechIntervals)
        {
            var start = Math.Max(interval.Start, lastEnd);
            var end = Math.Max(start, interval.End);
            if (start >= end)
            {
                continue;
            }

            var fadeStart = Math.Max(0, start - SpeechVolumeFadeDurationSeconds);
            var fadeInDuration = start - fadeStart;
            if (fadeInDuration > 0)
            {
                var fadeInStart = fadeStart.ToString("0.###", CultureInfo.InvariantCulture);
                var fadeInDurationText = fadeInDuration.ToString("0.###", CultureInfo.InvariantCulture);
                volumeCommands.Add(
                    $"{fadeInStart} volume@duck volume 1-(1-{duckingVolume})*(t-{fadeInStart})/{fadeInDurationText}");
            }

            var startText = start.ToString("0.###", CultureInfo.InvariantCulture);
            volumeCommands.Add($"{startText} volume@duck volume {duckingVolume}");

            var endText = end.ToString("0.###", CultureInfo.InvariantCulture);
            var fadeOutEnd = (end + SpeechVolumeFadeDurationSeconds).ToString("0.###", CultureInfo.InvariantCulture);
            volumeCommands.Add(
                $"{endText} volume@duck volume {duckingVolume}+(1-{duckingVolume})*(t-{endText})/{SpeechVolumeFadeDurationSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
            volumeCommands.Add($"{fadeOutEnd} volume@duck volume 1");
            lastEnd = end;
        }

        var commandFilter = volumeCommands.Count == 0
            ? string.Empty
            : $"asendcmd=c='{string.Join(";", volumeCommands)}',";
        var outputChannels = OutputChannelLayouts[outputChannelLayout];
        var centerChannel = outputChannels.Contains("FC", StringComparer.OrdinalIgnoreCase);
        var voiceMapping = string.Join(
            "|",
            outputChannels.Select(channel =>
                $"{channel}={(channel.Equals("FC", StringComparison.OrdinalIgnoreCase) || (!centerChannel && channel is "FL" or "FR") ? "c0" : "0*c0")}"));

        return $"[{originalInput}]asetpts=PTS-STARTPTS,{commandFilter}aformat=sample_fmts=fltp:channel_layouts={outputChannelLayout},aresample=48000,volume@duck=1:eval=frame[orig];" +
               $"[1:a:0]aformat=sample_fmts=fltp:channel_layouts=mono,aresample=48000,pan={outputChannelLayout}|{voiceMapping}[voice];" +
               "[orig][voice]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0[aout]";
    }

    private static string GetOutputChannelLayout(MediaStream audioTrack)
    {
        if (!string.IsNullOrWhiteSpace(audioTrack.ChannelLayout)
            && OutputChannelLayouts.TryGetValue(audioTrack.ChannelLayout.Trim(), out var layoutChannels)
            && (audioTrack.Channels is null or <= 0 || audioTrack.Channels == layoutChannels.Length))
        {
            return OutputChannelLayouts.Keys.First(layout =>
                string.Equals(layout, audioTrack.ChannelLayout.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        return audioTrack.Channels switch
        {
            1 => "mono",
            2 => "stereo",
            3 => "3.0",
            4 => "4.0",
            5 => "5.0",
            6 => "5.1",
            7 => "6.1",
            >= 8 => "7.1",
            _ => "stereo"
        };
    }

    private static string GetOutputAudioCodec(string channelLayout)
    {
        return channelLayout is "3.0" or "6.1" or "7.1" ? "aac" : "eac3";
    }

    private static string GetOutputBitrate(string codec, int channels)
    {
        if (codec == "aac" && channels >= 7)
        {
            return channels >= 8 ? "1024k" : "768k";
        }

        return channels switch
        {
            1 => "96k",
            2 => "192k",
            <= 4 => "256k",
            <= 6 => "512k",
            _ => "1024k"
        };
    }

    private static (MediaStream Track, int InputAudioIndex) ResolveAudioTrack(IReadOnlyList<MediaStream> audioStreams, int trackIndex)
    {
        if ((uint)trackIndex >= (uint)audioStreams.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(trackIndex), trackIndex, "The requested audio track was not found for this item.");
        }

        var audioTrack = audioStreams[trackIndex];
        var inputAudioIndex = audioTrack.IsExternal
            ? 0
            : audioStreams.Take(trackIndex).Count(stream => !stream.IsExternal);
        return (audioTrack, inputAudioIndex);
    }
}
