using System;

namespace Jellyfin.Plugin.VOT.Domain.Jobs;

/// <summary>
/// Describes a translation job.
/// </summary>
/// <param name="Id">The identifier of the job.</param>
/// <param name="Request">The request to process.</param>
/// <param name="State">The current state of the job.</param>
public sealed record TranslationJob(Guid Id, TranslationRequest Request, TranslationJobState State)
{
    /// <summary>
    /// Gets the identifier of the media library item.
    /// </summary>
    public Guid ItemId => Request.ItemId;
}
