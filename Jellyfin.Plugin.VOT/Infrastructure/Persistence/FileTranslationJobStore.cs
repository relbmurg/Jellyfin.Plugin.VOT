using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.VOT.Infrastructure.Persistence;

/// <summary>
/// Persists translation jobs as JSON in the Jellyfin plugin configuration directory.
/// </summary>
public sealed class FileTranslationJobStore : ITranslationJobStore, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileTranslationJobStore"/> class.
    /// </summary>
    /// <param name="applicationPaths">The Jellyfin application paths.</param>
    public FileTranslationJobStore(IApplicationPaths applicationPaths)
    {
        ArgumentNullException.ThrowIfNull(applicationPaths);
        _filePath = Path.Combine(applicationPaths.PluginConfigurationsPath, "Jellyfin.Plugin.VOT", "translation-jobs.json");
    }

    /// <inheritdoc />
    public async Task AddAsync(TranslationJob job, CancellationToken cancellationToken)
    {
        ValidateJob(job);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            if (jobs.Any(existingJob => existingJob.Id == job.Id))
            {
                throw new InvalidOperationException($"Translation job {job.Id} already exists.");
            }

            jobs.Add(job);
            await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<TranslationJob> AddOrGetActiveAsync(TranslationJob job, CancellationToken cancellationToken)
    {
        ValidateJob(job);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            var activeJob = jobs.FirstOrDefault(existingJob =>
                existingJob.ItemId == job.ItemId
                && existingJob.State is TranslationJobState.Queued or TranslationJobState.Processing);
            if (activeJob is not null)
            {
                return activeJob;
            }

            if (jobs.Any(existingJob => existingJob.Id == job.Id))
            {
                throw new InvalidOperationException($"Translation job {job.Id} already exists.");
            }

            jobs.Add(job);
            await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
            return job;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryReplaceFailedWithQueuedAsync(
        Guid failedJobId,
        TranslationJob queuedJob,
        CancellationToken cancellationToken)
    {
        ValidateJob(queuedJob);
        if (failedJobId == Guid.Empty)
        {
            throw new ArgumentException("A failed job identifier is required.", nameof(failedJobId));
        }

        if (queuedJob.State != TranslationJobState.Queued)
        {
            throw new ArgumentException("The replacement job must be queued.", nameof(queuedJob));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            var failedIndex = jobs.FindIndex(job => job.Id == failedJobId && job.State == TranslationJobState.Failed);
            if (failedIndex < 0
                || jobs[failedIndex].ItemId != queuedJob.ItemId
                || jobs.Any(job => job.ItemId == queuedJob.ItemId
                    && job.Id != failedJobId
                    && job.State is TranslationJobState.Queued or TranslationJobState.Processing)
                || jobs.Any(job => job.Id == queuedJob.Id))
            {
                return false;
            }

            jobs.RemoveAt(failedIndex);
            jobs.Add(queuedJob);
            await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranslationJob>> GetAllAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            return [.. jobs];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<TranslationJob?> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            return jobs.FirstOrDefault(job => job.Id == jobId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranslationJob>> GetByItemIdAsync(Guid itemId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            return [.. jobs.Where(job => job.ItemId == itemId)];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<TranslationJob?> TryClaimNextAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            var index = jobs.FindIndex(job => job.State == TranslationJobState.Queued);
            if (index < 0)
            {
                return null;
            }

            var claimedJob = jobs[index] with { State = TranslationJobState.Processing };
            jobs[index] = claimedJob;
            await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
            return claimedJob;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync(TranslationJob job, TranslationJobState expectedState, CancellationToken cancellationToken)
    {
        ValidateJob(job);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            var index = jobs.FindIndex(existingJob => existingJob.Id == job.Id && existingJob.State == expectedState);
            if (index < 0)
            {
                return false;
            }

            jobs[index] = job;
            await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryRemoveAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var jobs = await LoadJobsAsync(cancellationToken).ConfigureAwait(false);
            var index = jobs.FindIndex(job => job.Id == jobId);
            if (index < 0 || jobs[index].State is not (TranslationJobState.Failed or TranslationJobState.Cancelled or TranslationJobState.Completed))
            {
                return false;
            }

            jobs.RemoveAt(index);
            await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<TranslationJob>> LoadJobsAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        List<TranslationJob> jobs;
        var file = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        await using (file.ConfigureAwait(false))
        {
            jobs = await JsonSerializer.DeserializeAsync<List<TranslationJob>>(file, SerializerOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"The translation job store '{_filePath}' contains no JSON job list.");
        }

        foreach (var job in jobs)
        {
            ValidateJob(job);
        }

        if (jobs.Select(job => job.Id).Distinct().Count() != jobs.Count)
        {
            throw new InvalidDataException($"The translation job store '{_filePath}' contains duplicate job identifiers.");
        }

        if (!_initialized)
        {
            var recoveredJobs = false;
            for (var index = 0; index < jobs.Count; index++)
            {
                if (jobs[index].State == TranslationJobState.Processing)
                {
                    jobs[index] = jobs[index] with { State = TranslationJobState.Queued };
                    recoveredJobs = true;
                }
            }

            if (recoveredJobs)
            {
                await SaveJobsAsync(jobs, cancellationToken).ConfigureAwait(false);
            }

            _initialized = true;
        }

        return jobs;
    }

    private async Task SaveJobsAsync(List<TranslationJob> jobs, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath) ?? throw new InvalidOperationException("The translation job store path has no parent directory.");
        Directory.CreateDirectory(directory);

        var temporaryPath = _filePath + ".tmp";
        var contents = JsonSerializer.SerializeToUtf8Bytes(jobs, SerializerOptions);
        var file = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        await using (file.ConfigureAwait(false))
        {
            await file.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporaryPath, _filePath, overwrite: true);
        _initialized = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    private static void ValidateJob(TranslationJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Request);
        if (job.Id == Guid.Empty)
        {
            throw new InvalidDataException("A translation job must have a non-empty identifier.");
        }

        if (job.ItemId == Guid.Empty)
        {
            throw new InvalidDataException($"Translation job {job.Id} has no media item identifier.");
        }

        if (string.IsNullOrWhiteSpace(job.Request.SourceLanguage) || string.IsNullOrWhiteSpace(job.Request.TargetLanguage))
        {
            throw new InvalidDataException($"Translation job {job.Id} must specify source and target languages.");
        }

        if (!Enum.IsDefined(job.State) || !Enum.IsDefined(job.Request.Trigger))
        {
            throw new InvalidDataException($"Translation job {job.Id} contains an unsupported state or trigger.");
        }
    }
}
