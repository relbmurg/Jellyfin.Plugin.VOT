using System;

namespace Jellyfin.Plugin.VOT.Api.Contracts;

/// <summary>
/// Translation job details for the configuration page.
/// </summary>
/// <param name="Id">The job identifier.</param>
/// <param name="ItemId">The media library item identifier.</param>
/// <param name="ItemName">The media item name, if it is still in the library.</param>
/// <param name="SourceLanguage">The source language.</param>
/// <param name="TargetLanguage">The target language.</param>
/// <param name="State">The current job state.</param>
public sealed record TranslationJobSummary(
    Guid Id,
    Guid ItemId,
    string? ItemName,
    string SourceLanguage,
    string TargetLanguage,
    string State);
