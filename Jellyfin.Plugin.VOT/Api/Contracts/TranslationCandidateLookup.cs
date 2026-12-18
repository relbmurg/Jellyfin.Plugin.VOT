namespace Jellyfin.Plugin.VOT.Api.Contracts;

/// <summary>
/// Describes a candidate's current position in a filtered candidate list.
/// </summary>
/// <param name="Candidate">The candidate, if it is currently available for display.</param>
/// <param name="Position">The zero-based position in the filtered list, or -1 if unavailable.</param>
/// <param name="TotalCount">The number of candidates matching the filters.</param>
public sealed record TranslationCandidateLookup(TranslationCandidateSummary? Candidate, int Position, int TotalCount);
