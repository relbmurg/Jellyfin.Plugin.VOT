# Development guide

## Project goal

Jellyfin plugin for generating Russian voice-over audio and optional subtitles for movies and TV episodes with supported source audio tracks, using Yandex's unofficial video translation service.

## Product requirements

- Never modify the original media file.
- Save the translated voice-over as a separate mixed-audio sidecar beside the original media file; never modify the original media. Replace an existing translated audio sidecar.
- Preserve an existing standard subtitle sidecar. Save translated audio and optional subtitles returned by Yandex with the shared `<name>.<language>.VoiceOver` suffix: audio as `.VoiceOver.mka` and subtitles as `.VoiceOver.srt`, replacing existing VoiceOver sidecars on subsequent runs. Save audio if Yandex returns no subtitles.
- Mix the translated voice with the selected original-language track. Keep the original at 100% outside translated speech, duck it to the configured percentage during speech, begin ducking 0.5 seconds before speech, and fade volume changes smoothly. Merge speech intervals separated by less than 1 second.
- Support automatic translation after media is added, scheduled full-library scans for untranslated videos, and manual requests through the Jellyfin API. The add-event and full-library scan behaviors are independently configurable.
- Restrict translation to directories explicitly enabled by the user for each Jellyfin library; allow multiple directories per library and distinguish libraries by their IDs. Only movie, TV show, and mixed movie/TV libraries are eligible for scanning or translation.
- Require Google Drive OAuth credentials and an authorized Drive account before adding or retrying a job. Recheck Drive authorization and whether the media item's current path is still enabled immediately before processing a queued job.
- Skip automatic translation if an audio track in the target language already exists. An explicit manual request may rerun translation and replace the plugin's translated-audio sidecar, but only when its library path is enabled.
- Translate into Russian (`ru`). Source choices are English, Spanish, Italian, Chinese, Korean, German, French, Japanese, and automatic selection. For a selected language, prefer the track Jellyfin marks as default; otherwise use the first track in that language. In automatic mode, prefer a default track only when its language is supported; otherwise use the first supported-language track.
- Default source language: automatic selection (`auto`); target language is fixed to Russian (`ru`).
- Create a lightweight MP4 for translation: black video at 256×144 and 1 FPS, with the selected original audio track encoded as stereo AAC at 96 kbit/s.
- Upload only the lightweight copy to Google Drive. Share it only while Yandex processes it, then revoke public-link access and delete the temporary cloud copy on success, failure, or cancellation.
- Request translated audio and optional subtitles from Yandex VOT, download and validate the returned artifacts, then publish the sidecar files next to the original video.

## Decisions and constraints

- Yandex does not provide an official API for this voice-over workflow. Integration through `vot.js`/Yandex VOT is unofficial and may break if the service changes.
- Use the approach from [local-vot](https://github.com/SolidSnake1765/local-vot) as a reference for Google Drive and Yandex VOT, rather than invoking `vot-cli` directly. `vot-cli` works with video URLs and is not a direct fit for a particular local Jellyfin audio track.
- Google Drive authorization uses OAuth Device Flow; the Jellyfin server does not need a public callback URL. The administrator supplies OAuth client credentials in the plugin UI.
- Keep OAuth credentials and tokens out of the ordinary plugin configuration API. Store them encrypted using Jellyfin Data Protection. Never return secrets or tokens to the browser or write them to logs.
- In container deployments, set `HOME=/config` and persist Jellyfin's configuration/data volume, including its Data Protection key ring, across container recreation. Without `HOME=/config`, the key ring may be written inside the container and lost when it is recreated. If the key ring is lost, the plugin cannot decrypt the saved OAuth store; saving the client credentials again resets that store and requires reconnecting Google Drive.
- Use the narrow Drive scope `https://www.googleapis.com/auth/drive.file` for plugin-created temporary files.
- Prefer existing Jellyfin and .NET services; verify APIs against the project's actual Jellyfin SDK version rather than assuming signatures.

## Current implementation

The project has been organized into these folders:

```text
Jellyfin.Plugin.VOT/
├── Api/
│   ├── Contracts/
│   └── Controllers/
├── Application/
├── Configuration/
├── Contracts/
├── Domain/
│   ├── Jobs/
│   └── Media/
├── Infrastructure/
│   ├── GoogleDrive/
│   ├── Media/
│   ├── Persistence/
│   └── Yandex/
├── Tasks/
├── Plugin.cs
└── ServiceRegistrator.cs
```

Implemented groundwork includes:

- Translation request/job models and states.
- Coordinator, queue processor, handler, and their contracts.
- JSON-backed file job store with atomic state operations and recovery of jobs left in `Processing` after restart.
- Translation media source, Yandex client, temporary cloud share, and external media publisher contracts.
- Jellyfin media adapter that returns audio tracks with duration and channel metadata, and creates a temporary MP4 with black 256×144 video at 1 FPS and selected audio encoded as stereo AAC at 96 kbit/s. The Yandex-returned MP3 remains MP3 while it is used as the mix input. The mixed sidecar uses E-AC-3 in an audio-only Matroska (`.mka`) container for layouts supported by Jellyfin's bundled E-AC-3 encoder (up to 5.1). The selected source layout is preserved up to 7.1, speech is placed in the center channel where available, and AAC is used for 3.0, 6.1, and 7.1 because the bundled E-AC-3 encoder does not support those layouts. Layouts beyond 7.1 are downmixed to 7.1. Bitrate scales with the output channel count (192 kbit/s stereo, 512 kbit/s 5.1, 768 kbit/s AAC 6.1, 1024 kbit/s AAC 7.1). FFmpeg silence detection identifies speech intervals, gaps under 1 second are merged, original volume is smoothly ducked to the configured level starting 0.5 seconds before speech, and restored after speech. Temporary inputs, filter scripts, and outputs are cleaned up; the source media is not modified.
- Google Drive temporary-media workflow that uploads the MP4, creates a temporary public link, and revokes the permission and deletes the cloud copy after processing, including failure or cancellation.
- Yandex VOT client that requests translated audio and optional subtitles, validates and downloads the audio, converts returned subtitle cues to SRT, and continues successfully when subtitles are unavailable.
- Local external translation publisher that atomically publishes the mixed E-AC-3/AAC `<name>.<language>.VoiceOver.mka` sidecar and optional `<name>.<language>.VoiceOver.srt` through temporary files. It replaces existing translated VoiceOver audio and subtitle sidecars while preserving standard subtitle files. Previous sidecars are backed up and restored if publication fails.
- Language settings and configuration page with a fixed Russian (`ru`) target and source choices for English, Spanish, Italian, Chinese, Korean, German, French, Japanese, or automatic supported-track selection; includes the original-audio volume percentage during translated speech (default 20%, allowed range 0–100%).
- Google OAuth Device Flow, administrator-only endpoints, encrypted credentials/token vault, and a scheduled access-token refresh task.
- Per-library translation directory settings, displayed as separate library sections identified by library ID, with checkboxes for available library directories; only movie, TV show, and mixed movie/TV libraries are shown. Multiple directories can be enabled in each library and settings are persisted in the plugin configuration.
- A shared job precondition checks Google Drive configuration and authorization plus the item's current path against its library's enabled directories before enqueue/retry and again at the start of processing. Already queued jobs fail with a reason if either requirement has since become false; automatic enqueue logs and skips expected rejections.
- Google Drive temporary MP4 upload and public-link handling, with permission revocation and file deletion after success, failure, or cancellation.
- Yandex VOT client using the unofficial protobuf API, with audio and subtitle requests, status polling, cancellation, timeouts, response validation, and downloaded artifacts held in temporary files. Subtitle cue timestamps accept fractional millisecond JSON values and are rounded to the nearest millisecond when formatted as SRT.
- Administrator-only endpoints to enqueue translation jobs, list queued, processing, and completed jobs, inspect an individual job, retry failed jobs, cancel active jobs, and remove failed, cancelled, or completed jobs. Retrying atomically replaces the failed job record with its new queued attempt. Candidate discovery reads all job states separately so failed and cancelled jobs remain available for retry or re-enqueue.
- The administrator-only translation-management page is registered through `IHasWebPages` and `PluginPageInfo` with `EnableInMainMenu` enabled, an explicit display name, and a translate icon so it appears in the Jellyfin dashboard's Plugins navigation. The settings page is also a main-menu page and is listed first: Jellyfin Web uses the first menu-enabled page for a plugin's Settings button, so this ordering keeps that button pointed at settings while retaining the separate translations entry. The settings page remains dedicated to configuration and Google Drive OAuth. The management page displays queued/processing jobs and completed job history in a separate table before the combined movie and episode candidate list. Candidate rows include title, library, source/target languages, episode series/season/episode metadata, and current terminal/available state.
- The management page offers library and title/series filters and shared pagination for the combined candidate list (50 items per page). The pager is hidden when the results fit on one page. Both full-width tables have shaded headers, visible cell borders, and horizontal scrolling on narrow screens. Table and row markup, including headings and styles, is defined in native `<template>` elements in the page body because Jellyfin may embed only the body of a plugin HTML resource; rendering clones these templates. Jobs and candidates have separate grouped-action bars with their own clear-selection buttons; each clear button is hidden when its table has no selected rows.
- The page refreshes queued/processing jobs and completed history every 10 seconds while visible, stopping the timer on `pagehide`. Candidate rows load from the server cache when the page opens and are not polled; the `Обновить` button explicitly rebuilds the cache. Successful job actions patch only affected candidate rows and update paging totals. Applying filters and navigating pages are blocked until candidate selection is cleared. The jobs table supports grouped cancellation of selected queued/processing jobs and deletion of selected completed jobs. Candidate selection provides grouped retry, enqueue, and failed-job delete actions.
- State actions use the existing coordinator-backed API endpoints: `Available` enqueues, `Queued`/`Processing` cancels, `Failed` retries, and `Cancelled` enqueues a new manual request. No job state transition or deduplication is implemented in the browser.
- The administrator-only `GET /VOT/Translations/Candidates` endpoint accepts `type` (`Movie`, `Episode`, or `All`), optional `libraryId` and `search`, plus `page` and `pageSize` (1–100). It returns PascalCase `Items`, `TotalCount`, `Page`, `PageSize`, `IsPartial`, and `Warnings`; candidate summaries include item/library identity and names, media/episode metadata, source/target languages, state, optional job ID, and a failure-reason field. `POST /VOT/Translations/Candidates/Refresh` rebuilds the cache; a filtered item lookup supports point updates after job actions.
- Candidate discovery builds one Jellyfin catalog snapshot per cache refresh, constrained to ancestor IDs of supported libraries with enabled directory scopes, and reads all job states once. The Jellyfin `TranslationCandidateCacheTask` populates the cache on server startup and refreshes it hourly; the management page's `Обновить` action also forces an immediate refresh. Candidate read endpoints return only the existing cache snapshot. `GetCurrentJobsAsync` returns only queued, processing, and completed jobs for the jobs endpoint; snapshot creation uses `GetAllJobsAsync` to include failed and cancelled attempts. It reuses `LibraryTranslationScopeMatcher`, `TranslationLanguageMatcher`, `TranslationSourceLanguageSelector`, and `ITranslationMediaSource`; only items in enabled directories of supported libraries with a selectable configured source track are included, and Russian-audio items without a job are omitted. Queued, processing, and completed items are retained in the cache but hidden from the candidate list. Results are stably ordered by library, series, season, episode, title, then item ID. Candidate discovery is read-only; enqueue/retry still recheck Google Drive authorization and the item's current enabled directory through existing preconditions, and atomic coordinator/store behavior deduplicates concurrent requests.
- If audio metadata cannot be inspected for a candidate, the endpoint omits that item and returns a partial-data warning rather than reporting a complete result. Cancelled candidates can be manually enqueued again; failure details are not currently persisted by the job model, so the nullable `FailureReason` response field is not populated.
- Candidate-query performance investigation on one live server found that path resolution and repeated virtual-folder retrieval dominated library-scope matching. Reusing the normalized item directory and fetching virtual folders once per request reduced measured scope matching to about 0.26–0.32 seconds for 2,868 items; a representative run took 4.17 seconds overall (catalog query 3.00 s, audio-track inspection 0.89 s). Constraining the catalog query to two enabled library ancestor IDs returned 2,868 items versus 2,869 before the filter and did not materially reduce catalog-query time. These measurements are environment-specific; further optimization was paused because the dominant scope-matching overhead had been reduced and root filtering provided negligible reduction in this catalog.
- Terminal job removal is atomic: failed, cancelled, and completed jobs can be removed, while queued and processing jobs cannot. The management page uses the supported state-specific actions without adding a separate mutation path.
- Translation API responses preserve DTO property names in PascalCase; the settings and management pages read those fields directly.
- Registered translation coordinator, queue processor, and handler, with a scheduled task that processes queued jobs.
- Automatic enqueue for newly added videos with a supported configured source-language track (including automatic source selection), unless a Russian audio track already exists; active jobs are deduplicated atomically. Automatic source selection prefers a supported default track, then the first supported track. Manual translation requests may rerun when a Russian track exists, allowing replacement of the plugin's translated sidecar. Automatic and manual enqueue only accept items in enabled library directories and require configured, authorized Google Drive.
- The administrator can independently enable enqueue-on-add and a daily full-catalog scan. The scan queries video item types across the Jellyfin catalog and reuses the same automatic eligibility checks as add events, including configured library directories, existing target-language tracks, source-language availability, and Google Drive authorization. Scan-triggered jobs retain automatic target-language skip behavior.
- Dependency registration for the job store, media adapter, library event subscriber, temporary Drive service, Yandex VOT client, and Google OAuth services.
- Info-level logging traces queue and job lifecycle transitions, media-track selection, lightweight MP4 creation, audio mixing and detected speech intervals, Google Drive upload/share/cleanup, Yandex status polling and artifact download, and local sidecar publication.
- TUnit test project registered in `Jellyfin.Plugin.VOT.slnx`, with coverage for source-track selection, target-language skipping including library-scan jobs, per-library path matching and XML configuration serialization, queue precondition rejection and completion/failure/cancellation, recovery, concurrent active-job deduplication, failed/cancelled/completed job removal, temporary Drive cleanup, Yandex input and response handling (including fractional subtitle timestamps), and audio/subtitle sidecar publication and replacement. Candidate-query tests cover separate and combined movie/episode results with shared pagination, enabled-directory and library filtering, title/series search, stable ordering, source selection, Russian-track exclusion, queued/processing/completed-job exclusion, failed/cancelled job states, and partial metadata failures. A page-resource test checks that active and completed jobs precede candidates, the jobs list refreshes every 10 seconds, grouped job cancellation and completed-job deletion, template-based table rendering, state-specific candidate actions, pager and selection visibility, selection-aware refresh behavior, and polling cleanup.

## Dependencies and compatibility

- Supported Jellyfin server baseline: `12.4.0`.
- Target framework: `net10.0`.
- Direct Jellyfin package references and the plugin manifest `targetAbi` are aligned with Jellyfin `12.4.0`.
- TUnit tests run on Microsoft Testing Platform; the repository `global.json` selects the MTP `dotnet test` runner.

## Next work

1. Add focused tests for automatic library-event enqueue behavior and OAuth response handling.
2. Verify lightweight MP4 generation, speech detection, and mixed-audio filter commands against the FFmpeg version bundled with supported Jellyfin deployments; current tests cover orchestration but do not execute FFmpeg.

## Build and working-tree safety

From the repository root, build the plugin with:

```powershell
dotnet build .\Jellyfin.Plugin.VOT\Jellyfin.Plugin.VOT.csproj
```

Before editing, inspect `git status --short` and both staged and unstaged diffs. The repository may contain existing uncommitted changes. Preserve them; do not reset, revert, overwrite, or stage unrelated work. After code changes, build the project and run relevant tests if available.
