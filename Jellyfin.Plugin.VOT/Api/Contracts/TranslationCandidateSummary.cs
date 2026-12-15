using System;

namespace Jellyfin.Plugin.VOT.Api.Contracts;

/// <summary>
/// Describes an eligible media item and its current translation state.
/// </summary>
/// <param name="ItemId">The Jellyfin media item identifier.</param>
/// <param name="Name">The media item title.</param>
/// <param name="MediaType">The catalog type, Movie or Episode.</param>
/// <param name="SeriesName">The series title for an episode.</param>
/// <param name="SeasonNumber">The season number for an episode.</param>
/// <param name="EpisodeNumber">The episode number for an episode.</param>
/// <param name="LibraryId">The Jellyfin library identifier.</param>
/// <param name="LibraryName">The Jellyfin library name.</param>
/// <param name="SourceLanguage">The requested or selected source language.</param>
/// <param name="TargetLanguage">The requested target language.</param>
/// <param name="State">The current job state, or Available.</param>
/// <param name="JobId">The current or terminal translation job identifier.</param>
/// <param name="FailureReason">The job failure reason when available.</param>
public sealed record TranslationCandidateSummary(
    Guid ItemId,
    string Name,
    string MediaType,
    string? SeriesName,
    int? SeasonNumber,
    int? EpisodeNumber,
    string LibraryId,
    string LibraryName,
    string SourceLanguage,
    string TargetLanguage,
    string State,
    Guid? JobId,
    string? FailureReason);
