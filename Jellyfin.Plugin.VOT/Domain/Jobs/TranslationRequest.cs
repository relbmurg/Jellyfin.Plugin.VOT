using System;

namespace Jellyfin.Plugin.VOT.Domain.Jobs;

/// <summary>
/// Describes a request to translate a media library item.
/// </summary>
/// <param name="ItemId">The identifier of the media library item.</param>
/// <param name="SourceLanguage">The language spoken in the source media.</param>
/// <param name="TargetLanguage">The language to translate the media into.</param>
/// <param name="Trigger">What initiated the translation request.</param>
/// <param name="OriginalAudioVolumeDuringTranslationPercent">The original-audio volume percentage while translated speech is active.</param>
public sealed record TranslationRequest(
    Guid ItemId,
    string SourceLanguage,
    string TargetLanguage,
    TranslationTrigger Trigger,
    int OriginalAudioVolumeDuringTranslationPercent = 20);
