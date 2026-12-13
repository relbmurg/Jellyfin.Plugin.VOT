using System.Collections.Generic;

namespace Jellyfin.Plugin.VOT.Api.Contracts;

/// <summary>
/// Describes a Jellyfin library and its configured translation directories.
/// </summary>
public sealed record LibraryTranslationScopeSummary(
    string LibraryId,
    string Name,
    IReadOnlyList<string> LibraryDirectories,
    IReadOnlyList<string> AllowedDirectories);
