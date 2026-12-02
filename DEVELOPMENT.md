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
- Language settings and configuration page (`en` -> `ru`).
- Google OAuth Device Flow, administrator-only endpoints, encrypted credentials/token vault, and a scheduled access-token refresh task.
- Dependency registration for the job store and Google OAuth services.

The end-to-end translation flow is not implemented yet. In particular, Jellyfin media access, Drive upload/share/cleanup, Yandex translation, external-track publication, queue execution, manual enqueue endpoint, and automatic enqueue on media addition remain outstanding.

## Dependencies and compatibility

- Target framework: `net10.0`.
- Current direct Jellyfin package references: `Jellyfin.Controller` and `Jellyfin.Model` `12.4.0`.
- The original target mentioned Jellyfin `10.11.5`; package references were later updated to `12.4.0` as the latest stable NuGet version found during development. Confirm the intended Jellyfin server baseline and plugin compatibility before relying on APIs or shipping. Do not silently downgrade or claim compatibility with 10.11.5.
- No dedicated test project is currently present.

## Next work

1. Confirm the supported Jellyfin server version and align SDK references/manifest accordingly.
2. Implement a Jellyfin media adapter that enumerates audio streams and opens the selected audio track without modifying source media.
3. Prepare an audio-only translation input, upload it to Google Drive using the encrypted OAuth token, publish a temporary link for Yandex, and guarantee access revocation and cloud-file cleanup on success, failure, and cancellation.
4. Implement the Yandex VOT client, including polling, timeouts, cancellation, and explicit handling of service errors.
5. Save the returned audio beside the original via a temporary file and atomic rename; never overwrite the source or expose partial output as a finished track.
6. Add the user-facing enqueue/status/cancel API and wire queue processing into Jellyfin's lifecycle/scheduler.
7. Subscribe to the appropriate Jellyfin library event to enqueue eligible newly added media, while avoiding duplicates and respecting existing target-language tracks.
8. Add focused tests for language/default-track selection, queue state transitions/recovery, OAuth response handling, cleanup, and atomic publication.

## Build and working-tree safety

From the repository root, build the plugin with:

```powershell
dotnet build .\Jellyfin.Plugin.VOT\Jellyfin.Plugin.VOT.csproj
```

Before editing, inspect `git status --short` and both staged and unstaged diffs. The repository may contain existing uncommitted changes. Preserve them; do not reset, revert, overwrite, or stage unrelated work. After code changes, build the project and run relevant tests if available.
