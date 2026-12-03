# Development guide

## Project goal

Jellyfin plugin for generating a Russian voice-over track for English-language films and series using Yandex's unofficial video translation service.

## Product requirements

- Never modify the original media file.
- Save the translation as a separate external audio track beside the original media file. The output audio format is flexible.
- Support automatic translation after media is added and manual requests through the Jellyfin API.
- Skip translation if an audio track in the target language already exists.
- Select the source track from the configured source language: prefer the track Jellyfin marks as default; otherwise use the first track in that language.
- Default language pair: `en` to `ru`.
- A temporary audio-only copy may be uploaded to Google Drive for translation. Share it only as needed and revoke public-link access and delete the temporary cloud copy when processing finishes or fails.

## Decisions and constraints

- Yandex does not provide an official API for this voice-over workflow. Integration through `vot.js`/Yandex VOT is unofficial and may break if the service changes.
- Use the approach from [local-vot](https://github.com/SolidSnake1765/local-vot) as a reference for Google Drive and Yandex VOT, rather than invoking `vot-cli` directly. `vot-cli` works with video URLs and is not a direct fit for a particular local Jellyfin audio track.
- Google Drive authorization uses OAuth Device Flow; the Jellyfin server does not need a public callback URL. The administrator supplies OAuth client credentials in the plugin UI.
- Keep OAuth credentials and tokens out of the ordinary plugin configuration API. Store them encrypted using Jellyfin Data Protection. Never return secrets or tokens to the browser or write them to logs.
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
│   └── Persistence/
├── Tasks/
├── Plugin.cs
└── ServiceRegistrator.cs
```

Implemented groundwork includes:

- Translation request/job models and states.
- Coordinator, queue processor, handler, and their contracts.
- JSON-backed file job store with atomic state operations and recovery of jobs left in `Processing` after restart.
- Translation media source, Yandex client, and external audio publisher contracts.
- Jellyfin media adapter that enumerates audio tracks and uses Jellyfin's FFmpeg to extract a selected track into a temporary audio-only WAV without modifying the source media.
- Local external audio publisher that writes an MP3 sidecar through a same-directory temporary file and an atomic no-overwrite rename.
- Language settings and configuration page (`en` -> `ru`).
- Google OAuth Device Flow, administrator-only endpoints, encrypted credentials/token vault, and a scheduled access-token refresh task.
- Google Drive temporary audio upload and public-link handling, with permission revocation and file deletion after success, failure, or cancellation.
- Yandex VOT client using the unofficial protobuf API, with status polling, cancellation, timeouts, response validation, and downloaded audio held in a temporary file.
- Dependency registration for the job store, media adapter, temporary Drive service, Yandex VOT client, and Google OAuth services.

The end-to-end translation flow is not implemented yet. In particular, queue execution, the manual enqueue endpoint, and automatic enqueue on media addition remain outstanding.

## Dependencies and compatibility

- Supported Jellyfin server baseline: `12.4.0`.
- Target framework: `net10.0`.
- Direct Jellyfin package references and the plugin manifest `targetAbi` are aligned with Jellyfin `12.4.0`.
- No dedicated test project is currently present.

## Next work

1. Add the user-facing enqueue/status/cancel API and wire queue processing into Jellyfin's lifecycle/scheduler.
2. Subscribe to the appropriate Jellyfin library event to enqueue eligible newly added media, while avoiding duplicates and respecting existing target-language tracks.
3. Add focused tests for language/default-track selection, queue state transitions/recovery, OAuth response handling, Yandex response handling, cleanup, and atomic publication.

## Build and working-tree safety

From the repository root, build the plugin with:

```powershell
dotnet build .\Jellyfin.Plugin.VOT\Jellyfin.Plugin.VOT.csproj
```

Before editing, inspect `git status --short` and both staged and unstaged diffs. The repository may contain existing uncommitted changes. Preserve them; do not reset, revert, overwrite, or stage unrelated work. After code changes, build the project and run relevant tests if available.
