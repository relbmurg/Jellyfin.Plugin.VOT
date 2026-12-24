using System.Collections.Generic;

namespace Jellyfin.Plugin.VOT.Api.Contracts;

/// <summary>
/// A paged result of eligible translation candidates.
/// </summary>
/// <param name="Items">The candidates on the requested page.</param>
/// <param name="TotalCount">The number of matching candidates before pagination.</param>
/// <param name="Page">The one-based page number.</param>
/// <param name="PageSize">The requested number of candidates per page.</param>
/// <param name="IsPartial">Whether some candidates could not be inspected.</param>
/// <param name="Warnings">Non-sensitive descriptions of incomplete candidate inspection.</param>
public sealed record TranslationCandidatesPage(
    IReadOnlyList<TranslationCandidateSummary> Items,
    int TotalCount,
    int Page,
    int PageSize,
    bool IsPartial,
    IReadOnlyList<string> Warnings);
