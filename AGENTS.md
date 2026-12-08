# LCP.BE — Backend for Local Cinema Player

## Overview

.NET 9 ASP.NET Core web API that serves video files from a local disk to a web-based video player. Uses a JSON file as the metadata store.

## Architecture (Clean Architecture)

| Layer | Project | Subfolders | Purpose |
|---|---|---|---|
| Presentation | `LCP.API` | `Controllers/`, `Middleware/`, `BackgroundServices/`, `Authorization/` | REST API controllers, middleware, config |
| Business Logic | `LCP.BLL` | `Interfaces/`, `Services/`, `DTOs/` | Services, DTOs, mapping |
| Data Access | `LCP.DAL` | `Interfaces/`, `Repositories/`, `Configuration/` | Repositories, JSON file I/O |
| Domain | `LCP.Domain` | `Entities/` | Entities only |
| Tests | `LCP.Tests` | `Entities/`, `Helpers/`, `Services/`, `Fakes/` | xUnit coverage of the pure logic |

**Dependency flow:** `API → BLL → DAL → Domain` (no reverse dependencies)

**Notes:**
- `LCP.BLL/Helpers/` contains `CompilationPlanner.cs`, `PasswordGate.cs`, `PasswordHasher.cs`, `RelocationMatcher.cs`, `SearchHelper.cs`, `WatchSegmentNormalizer.cs`
- `LCP.Tests` (xUnit, `net9.0`) covers the pure logic: `CompilationPlanner`, `SearchHelper`, `PreviewSlice`, `RelocationMatcher`, `SmartGroupingService`, `WatchSegmentNormalizer`. Run with `dotnet test`

## Data Model

### `VideoMetadata` (LCP.Domain/Entities/)
```csharp
Id              : string   (GUID, auto-generated)
RelativePath    : string   (relative to LibraryRootPath)
SystemName      : string   (file name without extension)
NameEn          : string   (English title, empty until filled via PATCH)
NameLocal       : string   (local language title, empty until filled via PATCH)
CollectionId    : string?  (optional grouping, like a series/collection)
EpisodeNumber   : int      (default -1)
Type            : VideoType (enum: Anime=0, Film=1)
Tags            : List<string>
ProductionInfo  : List<string>
ThumbnailTimecode : double (default -1; seek position for thumbnail generation)
Duration        : double   (total seconds, set via ffmpeg on seed/sync)
LastTimeWatched : DateTime? (tracked via PATCH for StatisticsMode ordering)
PreviewSlices   : List<PreviewSlice> (5 × 5s segments spread across video for preview compilation)
```

### `PreviewSlice` (LCP.Domain/Entities/)
```csharp
class PreviewSlice {
    Start    : double  (seconds)
    Duration : double  (seconds)
}
```

Static methods:
- `CalculateSlices(double duration)` — evenly distributes 5 × 5s segments with up to 10s margin at start, 5s at end; margins shrink proportionally when the duration cannot afford them, the gap never goes negative (slices abut at worst) and the trailing slice is shortened so no slice runs past the end
- `CalculateRandomSlices(double duration)` — same count and same margin clamping, but randomizes each slice start within its zone; used by `POST /regenerate-slices`
- `AreWithinBounds(IReadOnlyList<PreviewSlice>, double duration)` — validates stored slices (in bounds, non-overlapping); used by sync to recompute bad legacy data

### `WatchRecord` / `WatchSegment` (LCP.Domain/Entities/)
```csharp
class WatchRecord {
    VideoId   : string
    NameEn    : string   (video NameEn at append time; informational, "" in older records)
    WatchedAt : DateTime (UTC, server time when the record is appended)
    Segments  : List<WatchSegment> (in watch order, overlaps kept)
}
class WatchSegment {
    Start    : int (whole seconds on the video timeline)
    Duration : int (whole seconds)
}
```

### `VideoType` (LCP.Domain/Entities/)
```csharp
enum VideoType { Anime = 0, Film = 1 }
```

### `VideoFileExtensions` (LCP.Domain/Entities/)

Static `IReadOnlySet<string> Supported` (`OrdinalIgnoreCase`): `.mp4 .mkv .avi .mov .wmv .flv .webm .m4v .ts`. Single source of truth for which files count as videos — consumed by `LibrarySyncService`, `LibraryStartupService` and the upload endpoint. `VideosController.GetContentType` keeps its own extension→MIME map, a separate concern.

### `SiteSettings` (LCP.Domain/Entities/)
```csharp
class SiteSettings {
    Theme          : string (default "dark")
    AnimeSpeedUp   : bool
    WarmCache      : bool   (pre-generate thumbnails/previews on list fetches)
    RandomSort     : bool   (randomize video order for list endpoints; stable seed per server start + setting toggle)
    Debug          : bool
    StatisticsMode : bool   (order videos by LastTimeWatched ascending)
    MostWatched    : bool   (collect watched segments into mostWatched.json; see Most Watched Log)
    VideoTypeFilter : List<VideoType> (empty = show all; filters GET /api/videos and GET /api/videos/paged)
}
```

### JSON Files (stored in `{LibraryRootPath}\SYSTEMFILES\`)

**`library.json`** — video metadata array:
```json
[
  {
    "id": "a1b2c3d4-...",
    "relativePath": "Movies\\Inception\\inception.mkv",
    "systemName": "inception",
    "nameEn": "Inception",
    "nameLocal": "",
    "collectionId": "Sci-Fi",
    "episodeNumber": -1,
    "type": 1,
    "tags": ["sci-fi"],
    "productionInfo": ["Studio A"],
    "thumbnailTimecode": 2,
    "duration": 8880,
    "lastTimeWatched": null,
    "previewSlices": [{ "start": 10, "duration": 5 }]
  }
]
```

**`tags.json`** — master tag list array:
```json
["sci-fi", "thriller"]
```

**`productionInfo.json`** — studio/studio list array:
```json
["Studio A", "Studio B"]
```

**`settings.json`** — site settings object:
```json
{
  "theme": "dark",
  "animeSpeedUp": false,
  "warmCache": false,
  "randomSort": false,
  "debug": false,
  "statisticsMode": false,
  "mostWatched": false,
  "videoTypeFilter": []
}
```

**`mostWatched.json`** — watch log array, one record per viewing, appended in order. Created on the first append:
```json
[
  {
    "videoId": "a1b2c3d4-...",
    "nameEn": "Inception",
    "watchedAt": "2026-09-14T18:42:07.1234567Z",
    "segments": [
      { "start": 21, "duration": 10 },
      { "start": 50, "duration": 17 }
    ]
  }
]
```

**JSON casing** — every store is read and written through `JsonStore.Options` (`LCP.DAL/Repositories/JsonStore.cs`): `WriteIndented`, `PropertyNamingPolicy = CamelCase` and `PropertyNameCaseInsensitive`. Files are written in camelCase, exactly as documented above, and PascalCase files written by older builds still load. Never deserialize a store without those options — a casing mismatch silently yields default values instead of failing.

## Configuration (`appsettings.json`)

```json
{
  "LibrarySettings": {
    "LibraryRootPath": "D:\\Media",
    "PasswordHash": "",
    "PasswordSalt": "",
    "SmartVideoGrouping": false,
    "MaxSyncDeletionRatio": 0.5,
    "ThumbnailCacheBytes": 67108864,
    "PreviewCacheBytes": 536870912,
    "MaxUploadBytes": 68719476736,
    "MinWatchSegmentSeconds": 5,
    "Compilation": {
      "MaxDurationSeconds": 600,
      "MergeGapSeconds": 3,
      "MinMomentSeconds": 5,
      "MaxMomentSeconds": 30,
      "MaxCandidatesPerCluster": 3,
      "MinDistanceSeconds": 5,
      "MaxCoveragePercent": 0.25,
      "MaxCoverageSeconds": 120,
      "VideoRepeatPenalty": 0.5,
      "Width": 1280,
      "Height": 720
    }
  }
}
```

- System file names (`library.json`, `tags.json`, `settings.json`, `mostWatched.json`) are hardcoded constants in `LibrarySettings.cs` — resolved under `{LibraryRootPath}\SYSTEMFILES\` via `ResolveSystemFilePath()`
- `LibraryRootPath` — root directory for video files. Full paths resolved as `LibraryRootPath + video.RelativePath`.
- `PasswordHash` / `PasswordSalt` — optional; base64 PBKDF2-SHA256 hash (100000 iterations, 32-byte output) and its base64 16-byte salt, checked by `POST /api/settings/check-password`. When either is empty the password gate is disabled: the fallback policy is satisfied without a session, `check-password` and `session` return `true`, and the frontend skips the prompt. Set both to require a login. Generate them with `POST /api/settings/hash-password` (Development only) and paste the result into `appsettings.json`
- `SmartVideoGrouping` — when `true`, automatically groups videos by common system name prefix on seed/sync (see Smart Video Grouping below)
- `MaxSyncDeletionRatio` — optional (default `0.5`); fraction of entries sync may prune in one pass. Above it, pruning is skipped and logged at error level. Ignored for libraries with fewer than 10 entries and for values outside `(0, 1)`
- `MaxUploadBytes` — optional (default `68719476736`, 64 GB); largest file `POST /api/videos/new` accepts. The action attributes cap the request at a hard 200 GB ceiling; this value is enforced inside the action against `IFormFile.Length`
- `MinWatchSegmentSeconds` — optional (default `5`); watch segments shorter than this are not written to `mostWatched.json` (see Most Watched Log)
- `Compilation` — optional (`CompilationSettings`, `LCP.DAL/Configuration/`); every knob of the compilation algorithm, all defaults shown above (see Compilation)
- `ThumbnailCacheBytes` / `PreviewCacheBytes` — optional (defaults `67108864` / `536870912`); byte budgets for the in-memory thumbnail and preview LRU caches. Non-positive values are clamped to 1 byte, which still keeps a single entry resident

## DTOs (LCP.BLL/DTOs/)

| DTO | Fields | Purpose |
|---|---|---|
| `VideoDto` | mirrors `VideoMetadata` | API response for video data |
| `UpdateVideoRequest` | all fields nullable (string?, int?, VideoType?, List&lt;string&gt;?, double?) | PATCH body — only non-null fields are applied |
| `PagedResult<T>` | `Items`, `Page`, `PageSize`, `TotalCount`, `TotalPages` (computed) | Generic paginated response |
| `CollectionDto` | `Id` (string), `Count` (int) | Collection listing |
| `SettingsDto` | mirrors `SiteSettings` | Site settings response |
| `WatchRecordRequest` | `record(string VideoId, List<WatchSegmentRequest> Segments)` | `POST /api/most-watched` body |
| `WatchSegmentRequest` | `record(double Start, double Duration)` | Raw segment in seconds, before normalization |
| `CompilationDto` | `Id`, `Duration`, `Moments` (`CompilationMomentDto`: `VideoId`, `NameEn`, `Offset`, `Start`, `Duration`, `Speed`) | `POST /api/compilation` response; moments in playback order. `Start`/`Duration` are source seconds, `Speed` the playback rate baked in, so a moment occupies `Duration / Speed` seconds; `Offset` and `CompilationDto.Duration` are on that compilation timeline |
| `MomentCluster` / `CompilationCandidate` / `SelectedMoment` | records | Derived stages of `CompilationPlanner` |
| `CompilationClip` | `record(string VideoPath, double Start, double Duration, double Speed)` | ffmpeg input for one compilation piece |
| `PreviewResolution` | enum `Preview144`, `Preview360` | Preview quality selector |
| `PreviewResult` | `record(byte[] Data, DateTime LastModified, string Version)` | Preview clip with etag support |
| `ThumbnailResult` | `record(byte[] Data, DateTime LastModified, string Version)` | Thumbnail frame with etag support |
| `MediaIdentity` | `record(string Version, DateTime LastModified)` | Content identity resolved without generating anything; backs the pre-generation `304` |

## API Endpoints

| Method | Route | Description |
|---|---|---|
| GET | `/api/videos` | List all videos. Optional `search` param ranks by trigram score. There is no delete endpoint and no soft-delete flag: entries leave the library only when sync finds their file gone |
| GET | `/api/videos/paged?page=1&pageSize=20&tags=sci-fi&tags=thriller` | Paginated list. Optional `tags` / `productionInfo` params filter by any matching value, `search` ranks by trigram score |
| GET | `/api/videos/{id}` | Get single video |
| PATCH | `/api/videos/{id}` | Update metadata fields (NameEn, NameLocal, CollectionId, EpisodeNumber, Type, Tags, ThumbnailTimecode, LastTimeWatched) |
| GET | `/api/videos/{id}/similar?page=1&pageSize=20` | Paginated similar videos by tag overlap (see Scoring Algorithm below) |
| GET | `/api/videos/{id}/stream` | Stream full video file with range processing support (Content-Type mapped by extension) |
| GET | `/api/videos/{id}/thumbnail?t=30&noCache=false` | Return JPEG thumbnail frame (image/jpeg). `t` seeks to a specific second; omit for stored ThumbnailTimecode. Both forms are cached, and `t` equal to the stored timecode resolves to the same cache entry as omitting it. `noCache=true` drops the video's entries and forces regeneration, ignoring `If-None-Match` |
| POST | `/api/videos/{id}/regenerate-slices` | Regenerate random preview slices for a video |
| GET | `/api/videos/{id}/preview?resolution=144` | Return 25s MP4 preview clip (video/mp4, supports Range). Resolution: `Preview144` or `Preview360` |
| GET | `/api/tags` | List all master tags |
| POST | `/api/tags` | Add a tag (body: plain string) |
| DELETE | `/api/tags/{tag}` | Remove a tag (also strips from all videos) |
| GET | `/api/collections?page=1&pageSize=20` | Paginated list of collection IDs with video count |
| GET | `/api/collections/{collectionId}/videos?page=1&pageSize=20` | Paginated videos in a collection. Without `search`, ordered by `EpisodeNumber` ascending with `-1` entries last (then `SystemName`); `RandomSort`/`StatisticsMode` do not apply. With `search`, ordered by search score. |
| GET | `/api/settings` | Get site settings (Theme, AnimeSpeedUp, WarmCache, Debug, StatisticsMode) |
| PUT | `/api/settings` | Update site settings |
| GET | `/api/settings/gate-enabled` | Whether a password gate is configured; never returns the hash, salt or its length. `[AllowAnonymous]` |
| POST | `/api/settings/check-password` | Log in: verifies the password against `PasswordHash`/`PasswordSalt` and issues the session cookie; returns `true` without a cookie when the gate is disabled. `[AllowAnonymous]` |
| POST | `/api/settings/hash-password` | Development only: returns `PasswordHash`/`PasswordSalt` for a submitted password; `404` in other environments. Requires authentication |
| POST | `/api/settings/logout` | Clear the session cookie |
| GET | `/api/settings/session` | Whether the caller is authenticated, or `true` when the gate is disabled. `[AllowAnonymous]` |
| POST | `/api/most-watched` | Append a watch record (body: `WatchRecordRequest`). `409` when `MostWatched` is off, `400` on a negative start/duration, `404` for an unknown video, otherwise `204` (see Most Watched Log) |
| POST | `/api/compilation?rebuild=false` | Build the compilation (or reuse the stored one when the selection is unchanged and `rebuild` is false). Synchronous, can take minutes. `404` when nothing qualifies, `500` when ffmpeg fails (see Compilation) |
| GET | `/api/compilation/{id}/stream` | Compilation MP4 from memory (Range supported, `no-store`). `404` unless `id` is the currently stored compilation |
| GET | `/api/videos/random` | Return a random video |
| POST | `/api/videos/new` | Upload a new video file (`IFormFile`). Rejects extensions outside `VideoFileExtensions.Supported` and files larger than `LibrarySettings.MaxUploadBytes`, both with `400 {"error": "..."}`. The write is atomic (see Upload Atomicity below); I/O failures also return `400` |
| GET | `/api/production-info` | List all studios |
| GET | `/api/production-info/info` | Detailed production info with video counts |
| POST | `/api/production-info` | Add a studio (body: plain string) |
| DELETE | `/api/production-info/{studio}` | Remove a studio |
| POST | `/api/sync` | Trigger library synchronization (re-runs sync logic) |
| GET | `/api/system/export/info` | Backup metadata (JSON with byte/video counts) |
| GET | `/api/system/export` | Download full backup as ZIP archive |
| POST | `/api/system/shutdown` | Graceful server shutdown (via `IHostApplicationLifetime`) |

## Most Watched Log

Records which stretches of each video were watched, into `SYSTEMFILES\mostWatched.json`. Only active while `SiteSettings.MostWatched` is on.

- The frontend player tracks segments and posts one record per viewing when it ends: leaving the player, switching to another video, or `pagehide` (tab close/reload). A seek closes the current segment; a pause does not
- `MostWatchedController` checks the setting, rejects negative values, verifies the video exists, then calls `IWatchRecordService.RecordAsync`
- `WatchSegmentNormalizer.Normalize` (pure, tested) drops segments shorter than the `minDurationSeconds` argument (`WatchRecordService` passes `LibrarySettings.MinWatchSegmentSeconds`) using the raw duration, then rounds `Start` and `Duration` to whole seconds with `MidpointRounding.AwayFromZero`. Order and overlaps are kept
- `WatchRecordService` stamps `WatchedAt` with `DateTime.UtcNow` when appending, i.e. the moment the viewing ended and was posted. Records written before the field existed deserialize with `0001-01-01T00:00:00`
- When no segment survives, nothing is appended
- `WatchRecordService` also stores the video's `NameEn` (passed by the controller) for readability; nothing reads it back
- `JsonWatchRecordRepository` has no cache: every append reads and rewrites the file under its `SemaphoreSlim`; `GetAllAsync` reads the file under the same lock. There is no read endpoint
- Records are never pruned or modified, by design: entries for videos that sync later removes stay in the log, and consumers (Compilation) skip them instead
- Export and `export/info` include the file; import restores it, and creates `[]` when the archive has none

## Compilation

One MP4 spliced from the most watched moments. Spec: `docs/comp alg.md`. Works on accumulated data regardless of `SiteSettings.MostWatched`.

**`CompilationPlanner`** (`LCP.BLL/Helpers/`, pure, tested) — `Plan(records, videoDurations, CompilationSettings)`; input records are never mutated. Stages:
1. `BuildClusters` — records whose `VideoId` is not in `videoDurations` are skipped; segments clipped to the video duration (unknown duration = no clip). Per video, moments sorted and merged when `start <= clusterEnd + MergeGapSeconds`. `MomentCluster` holds `Start`, `End`, `MomentCount`, `WatchedSeconds`, `Heat` (views per second, overlaps counted), `Popularity` = `WatchedSeconds / Duration`
2. `BuildCandidates` — up to `MaxCandidatesPerCluster` windows per cluster: best average heat over `min(MaxMomentSeconds, free run)` seconds (runs shorter than `MinMomentSeconds` skipped; ties → longer, then earlier), zero-heat edges trimmed down to `MinMomentSeconds`; each pick blocks itself ± `MinDistanceSeconds`. `Score = BaseScore(popularity)` = popularity (single extension point)
3. `Select` — greedy. Each round re-evaluates every candidate: seconds within `MinDistanceSeconds` of an already selected moment of the same video are blocked; the best window inside the remaining free seconds is taken, capped by `MaxMomentSeconds`, remaining total (`MaxDurationSeconds`) and remaining coverage `min(duration * MaxCoveragePercent, MaxCoverageSeconds)` (`MaxCoverageSeconds` alone when duration unknown). Below `MinMomentSeconds` → candidate dropped. `score = BaseScore(windowPopularity) * freeRatio / (1 + VideoRepeatPenalty * selectedFromVideo)`. Tie-break: score, popularity, `VideoId` ordinal, start. Selected moments never overlap, so coverage = sum of durations
- The plan is deterministic; playback order is shuffled afterwards in `CompilationService`

**`CompilationService`** (singleton):
- Eligible videos: library snapshot filtered by `SiteSettings.VideoTypeFilter` (only that filter) and existing files
- Speed per video: `2.0` when `SiteSettings.AnimeSpeedUp` and `Type == Anime`, otherwise `1.0` — the same 2x rule the player applies. The planner stays speed-agnostic, so `MaxDurationSeconds` caps source seconds and a compilation with anime in it plays back shorter
- Builds serialize on a `SemaphoreSlim`. Fingerprint = sorted `videoId:start:duration:speed` of the plan; same fingerprint and `rebuild=false` → stored compilation returned without ffmpeg. Toggling `AnimeSpeedUp` therefore forces a rebuild
- Holds only the latest compilation (`byte[]` + `CompilationDto`); a new build replaces it, previous ids then `404`. Nothing is written to disk except ffmpeg temp files
- `CompilationDto.Moments[].NameEn` = library `NameEn`, falling back to `SystemName`

**`VideoProcessingService.GenerateCompilation`** — each clip encoded to a temp MP4 (2 in parallel, each under the global ffmpeg limiter, `FfmpegConvertTimeoutSeconds` each) with direct `ffmpeg` process calls: accurate `-ss`/`-t`, scale+pad to `Width`x`Height`, 30 fps, yuv420p, libx264 veryfast CRF 23, AAC 160k 48 kHz stereo; sources without an audio stream (detected from `ffmpeg -i` output) get `anullsrc` silence of the played length. `Speed > 1` prepends `setpts=PTS/{speed}` to the video chain and `atempo={speed}` to the audio chain, so `-t` still cuts `Duration` source seconds and the clip lasts `Duration / Speed`. Then concat demuxer `-c copy -movflags +faststart`. Temp dir always deleted

## Upload Atomicity

`VideoService.AddVideoFileAsync` never leaves a file without a metadata entry:

1. The stream is written to `{LibraryRootPath}\.lcp-upload-{guid}.tmp` — same volume, so the later move is a rename; the `.tmp` extension keeps sync from indexing it.
2. `ProbeDuration` runs on the temp file, before any name is claimed.
3. The destination name is claimed by `File.Move` in a retry loop (`sample.mp4`, `sample (1).mp4`, …, max 1000 attempts). The move itself is the claim, so concurrent uploads of the same filename cannot collide.
4. The metadata entry is committed last, via `IVideoRepository.MutateAsync`.
5. A `finally` block deletes the temp file always, and the moved file too when the metadata commit failed. Cleanup failures are logged at warning level through `ILogger<VideoService>`.

`IOException` and `UnauthorizedAccessException` return `null`, which `VideosController.Add` turns into `400 {"error": "Failed to add video"}`. Other exceptions propagate to `ExceptionHandlingMiddleware`.

## Startup Jobs (`LCP.API/BackgroundServices/`)

`LibraryStartupService` is a single `BackgroundService`. Its `ExecuteAsync` runs off the startup path, so Kestrel starts listening immediately, and it performs both phases in order inside one task.

| Phase | Order | Description |
|---|---|---|
| Seed | 1st | Creates `SYSTEMFILES` folder if missing; if JSON file is empty, scans `LibraryRootPath` for video files and populates it; seeds tags file from existing video tags; creates default settings.json if missing; sets default ThumbnailTimecode (2s) for each video; runs Smart Video Grouping when enabled |
| Sync (`LibrarySyncService`) | 2nd | Backs up `library.json` to `SYSTEMFILES\backups\library-{yyyyMMdd-HHmmss}.json` (last 10 kept; skipped when the file is empty or malformed); bidirectional sync: first reattaches entries whose file merely moved (see Relocation Detection below), then removes entries whose file is missing from disk unless the share of missing entries exceeds `MaxSyncDeletionRatio`; adds new JSON entries for files found on disk; fills missing `PreviewSlices` and recomputes stored ones that are out of bounds or overlapping; strips orphaned tags (not in master tag list); runs Smart Video Grouping when enabled |

Both phases run once per startup, sequentially, so they never race on `library.json`. The `stoppingToken` is honoured in the seed scan loop, so shutdown during indexing exits promptly. Any failure is caught and logged; it never aborts host startup. Progress and completion are logged via `ILogger<LibraryStartupService>`. `IVideoRepository` is Singleton so the in-memory cache is shared across all consumers.

## Similar Videos Scoring Algorithm

Uses `ScoreAndInterleave` in `VideoService.cs`:
1. For each other video, count matching tags and compute overlap percentage: `matchCount / max(queryTagCount, videoTagCount)`
2. Sort by `matchCount` descending then by `percent` descending → list A
3. Sort by `percent` descending then by `matchCount` descending → list B
4. Round-robin interleave from A and B, deduplicating by ID

## Warm Cache Behavior

Warming lives in `MediaWarmupService` (`LCP.BLL/Services/MediaWarmupService.cs`, singleton). It is triggered only by the paged endpoints `VideosController.GetPaged()` and `CollectionsController.GetVideos()` via `IMediaWarmupService.QueueWarm(videoIds, HttpContext.RequestAborted)`. The unpaginated `VideosController.GetAll()` no longer warms, since it returns the whole library.

When `WarmCache` is enabled in site settings, a pass pre-generates thumbnails and 144p previews for the returned page using `Parallel.ForEachAsync` with `MaxDegreeOfParallelism = 2`, in the background. The pass:

- is guarded by a `SemaphoreSlim(1,1)` acquired with `Wait(0)` — a request is skipped outright while another pass is running, so passes never stack
- observes the request's `CancellationToken`, so a client disconnect aborts warming
- logs per-video failures and pass-level failures instead of swallowing them

Generation itself is deduplicated per cache key by `InFlightCoalescer<T>` in `ThumbnailService`/`PreviewService`, and all ffmpeg work is throttled process-wide by a static `SemaphoreSlim(Math.Max(1, Environment.ProcessorCount / 2))` in `VideoProcessingService`.

**Cancellation** — `GetThumbnailAsync`/`GetPreviewAsync` take a `CancellationToken` (controller passes `HttpContext.RequestAborted`, warmup its pass token). `InFlightCoalescer` ref-counts waiters per key: a caller whose token fires stops waiting immediately; the shared generation is cancelled only when the last waiter leaves. An abandoned flight is never joined — the next caller starts a fresh one. Cancellation stops waiting for the ffmpeg limiter (`FfmpegLimiter.Wait(token)`) and aborts a running `FFMpegConverter` (`RunConverterBounded`); `OperationCanceledException` propagates instead of being logged as a generation failure. Probe, compilation and upload paths are not cancellable.

## Relocation Detection

Sync resolves moved files before pruning, so moving a video to another folder keeps its `Id` and all metadata (tags, names, `CollectionId`, `ThumbnailTimecode`, `LastTimeWatched`, `PreviewSlices`) instead of dropping the entry and re-adding the file as a new one. Thumbnail/preview caches are keyed by `Id`, so they stay valid too.

`RelocationMatcher.Match` (`LCP.BLL/Helpers/RelocationMatcher.cs`) pairs entries with no file on disk against files on disk with no entry. It is a pure function over (missing entries, untracked paths, probed durations), so it is covered directly by `LCP.Tests`:

1. Candidates must share the exact file name (with extension, `OrdinalIgnoreCase`). A renamed file is never matched.
2. Within a file-name group, pairs are first resolved by duration: an entry matches when exactly one untracked path is within `RelocationMatcher.DurationToleranceSeconds` (1s) of its stored `Duration` **and** that path is within tolerance of exactly one entry. Durations of `0` (unknown / failed probe) never match here.
3. Leftovers pair only when exactly one entry and one path remain in the group, and their durations do not conflict (both known and more than 1s apart). This covers entries seeded before durations were probed.
4. Ambiguous groups (several same-named files moved at once with indistinguishable durations) are left alone and fall through to the normal prune/add path.

Relocated paths are excluded from the `MaxSyncDeletionRatio` guard, so reorganizing the whole library into new folders rewrites paths instead of tripping the guard.

## Smart Video Grouping

When `SmartVideoGrouping: true` in `appsettings.json`, the seed and sync jobs automatically assign `CollectionId` to videos based on their `SystemName`:

1. Videos with an existing `CollectionId` are **never touched**
2. For each video without a `CollectionId`, a "clean name" is derived by:
   - Lowercasing
   - Stripping `ep` / `ep{NUMBER}` / `ep {NUMBER}` patterns (case insensitive, word-boundary aware)
   - Stripping trailing numbers
   - Trimming whitespace
3. Videos with the same clean name form a **group**; the clean name becomes the group's `CollectionId`
4. Single-video groups have their `CollectionId` set to `"default"`
5. Videos with empty or unparsable `SystemName` also go into `"default"`
6. **Prefix matching**: a solo video whose clean name starts with a multi-video group's key is absorbed into that group. When several multi-video keys match, the **longest** one wins; equal lengths are broken by ordinal comparison of the keys, and the solo keys are processed in ordinal order, so the outcome never depends on dictionary enumeration order
7. **Absorption is not transitive**: the set of multi-video keys is computed once from the original grouping. A group that only reaches two videos by absorbing a solo one is not itself a candidate target for further absorption in the same pass

**Example:**
```
funny video cat 1        → clean: "funny video cat"    → group "funny video cat"
funny video cat ep 5     → clean: "funny video cat"    → group "funny video cat"
funny video dog ep1      → clean: "funny video dog"    → group "funny video dog"
funny video dog and puppet → clean: "funny video dog and puppet" → prefix match → group "funny video dog"
funny video bird         → clean: "funny video bird"   → group "default"
```

All videos are included in grouping logic.

## Key Conventions

- **Create endpoint** — `POST /api/videos/new` uploads video files; JSON file is also managed via seed/sync services
- **Trigram search** — `GET /api/videos?search=` uses trigram fuzzy matching on video names (not substring comparison). `SearchHelper.TrigramSimilarity(text, query)` scores word-boundary padded trigrams (`pg_trgm` convention: two leading spaces, one trailing per word) with the Jaccard coefficient (`intersection / union`), then combines it with a directional affinity boost — `0.8` when the query starts the title or any word in it, `0.6` when it merely occurs inside, both scaled by `min(1, queryLength / 3)` so one- and two-character queries cannot claim a full match — via `jaccard + (1 - jaccard) * affinity`. `SearchHelper.ScoreVideo` takes the best score across `SystemName`, `NameEn`, `NameLocal`; the inclusion cutoff is the public `SearchHelper.MinScore` (`0.25`), the single home of the threshold — `VideoService` filters on it rather than a literal. The three list endpoints share one `VideoService.RankBySearch` helper, so search ranking has a single definition
- **Media cache identity** — `MediaVersion` (`LCP.BLL/Services/MediaVersion.cs`) derives a deterministic version from the source file (`LastWriteTimeUtc` truncated to whole seconds + byte length) plus a per-request discriminator, as the first 8 bytes of a SHA-256 over the three. Never use `DateTime.UtcNow`: the version has to survive a cache eviction and a process restart, otherwise every restart re-downloads every image. Doubles enter the discriminator via `MediaVersion.Format` (`"R"`, invariant) so a value that round-trips through JSON hashes identically. The version is part of the cache key, so a video edited on disk yields a new key instead of a stale hit, and `Last-Modified` reports the source file's mtime.
- **Thumbnails** — generated on demand via `FFMpegConverter.GetVideoThumbnail()`; cached in memory (`MediaCache<ThumbnailResult>` keyed by `{id}_{timecode}_{version}` — byte-bounded LRU, limit `LibrarySettings.ThumbnailCacheBytes`, default 64 MB). `GetThumbnailAsync(id, timecode = null)` is the only entry point: a null timecode resolves to the stored `ThumbnailTimecode`, so `?t=` at the stored value shares the entry that warmup and the plain URL populate. Scrubbing at other timecodes is cached and coalesced too. Cache invalidated on PATCH (ThumbnailTimecode) or `?noCache=true`, both by key prefix.
- **Previews** — generated on demand via `FFMpegConverter.ConvertMedia` (segments) + `ConcatMedia` compilation (25s clip, 144p/360p, no audio, ultrafast preset); cached in memory as `MediaCache<PreviewResult>` keyed by `{id}_{resolution}_{version}`, where the version covers the resolution and the slice list — byte-bounded LRU, limit `LibrarySettings.PreviewCacheBytes`, default 512 MB. Regenerated slices therefore produce a new key and a new ETag. `InvalidateCache(id)` removes every resolution by key prefix. Single-slice previews use direct conversion without temp files.
- **Conditional requests** — `VideosController` resolves `GetIdentityAsync` first and answers `304` **before** calling the generating method. Never generate and then compare: on a cold cache a revalidation would otherwise cost a full ffmpeg run for a body that is never sent. After generating, `ApplyValidators` re-stamps the headers from the result so the served bytes and the ETag cannot disagree.
- **Thread safety** — `JsonVideoRepository`, `JsonTagRepository`, `JsonSettingsRepository`, `JsonWatchRecordRepository` use `SemaphoreSlim(1,1)` per instance. `InvalidateCacheAsync` awaits that semaphore like every other member; never block on it with `Wait()` from an async method
- **Video cache is copy-on-write** — `JsonVideoRepository` holds one immutable `IReadOnlyList<VideoMetadata>` snapshot. `GetSnapshotAsync()`, `GetByIdAsync()` and `GetByCollectionIdAsync()` hand out that shared instance without cloning, so a list request costs no deep copy of the library. In exchange **callers must treat everything a read returns as read-only**. Writes go through `MutateAsync`/`SaveAllAsync`, which deep-copy once, mutate the copy and publish it as the new snapshot only after the file write succeeds — so entries in a snapshot already handed out are never mutated underneath a reader, and a failed write leaves no unsaved state visible
- **Read-modify-write on videos** — never `GetSnapshotAsync()` + mutate + `SaveAllAsync()`: the lock is released between the two calls, so concurrent writers overwrite each other. Use `IVideoRepository.MutateAsync(entries => (changed, result))`, which holds the lock across the whole sequence and persists only when the delegate reports `changed`. The delegate is synchronous by design — do any async work (`ProbeDuration`, settings/tag reads) *before* the call, and never call another `IVideoRepository` method inside it (`SemaphoreSlim` is not reentrant → instant deadlock). The delegate gets the live cache list, so return a `Clone()` of anything the caller keeps. Cross-service cache invalidation (`InvalidateInfoCache()`, `InvalidateCache(id)`) stays outside the delegate. When the persist throws, `MutateAsync` and `SaveAllAsync` drop the in-memory cache before rethrowing, so the next read reloads the last state that actually reached disk
- **Video streaming** — uses ASP.NET Core `PhysicalFile` with `enableRangeProcessing: true` for seek support; maps file extensions to MIME types
- **CORS** — restricted to an explicit origin list from `Cors:AllowedOrigins` (defaults to `http://localhost:4200` when absent or empty); any header/method allowed, credentials allowed. Both supported deployments are same-origin (dev proxy via `LCP.FE/proxy.conf.json`, prod SPA served from `wwwroot`), so no wildcard origin is needed
- **Global error handling** — `ExceptionHandlingMiddleware` catches unhandled exceptions, logs them with path/method, returns JSON `{ error, statusCode }` with 500. If the response has already started (streaming endpoints: export, video stream/preview), it logs and calls `context.Abort()` instead of writing — the client sees a broken transfer rather than a truncated body with `200 OK`. Client disconnects (`OperationCanceledException` with `RequestAborted`) are logged at information level, not as errors
- **Logging** — Serilog to console only (no file output)
- **Nullable enabled** — follow `?` annotations for nullable reference types
- **One settings read per request** — `VideoService` reads `ISettingsRepository.GetAsync()` once per public method and threads the result through `ApplyOrdering` / `FilterByType`; those helpers are static and take `SiteSettings?` rather than fetching it themselves
- **Tests** — `LCP.Tests` covers the pure logic (`SearchHelper`, `PreviewSlice`, `RelocationMatcher`, `WatchSegmentNormalizer`, `SmartGroupingService` via `InMemoryVideoRepository`). New pure functions belong there; keep them free of file and ffmpeg I/O so they stay testable
- **No comments in code** — keep source files clean
- **RandomSort** — when enabled, videos in `GET /api/videos`, `GET /api/videos/paged`, and `GET /api/collections/{id}/videos` are shuffled deterministically using a seed that persists per server start and regenerates when RandomSort is toggled off→on. This guarantees no duplicates or gaps across pagination requests since the order is stable for the same seed.
- **Filters never reorder** — tag and studio filters in `GET /api/videos/paged` are pure `Where` predicates (a video must match at least one selected tag AND at least one selected studio when both are supplied). Ordering precedence is: search relevance when a search term is present, otherwise a single descending sort by combined match score (tag matches + studio matches) with the base ordering (`RandomSort` / `StatisticsMode`) preserved within equal scores by the stable sort. Never re-sort after `ApplyOrderingAsync`.
- **Authentication** — cookie scheme (`lcp_session`, HttpOnly, SameSite=Lax, 7-day sliding expiration). A fallback authorization policy requires an authenticated user on every MVC endpoint, so new controllers are protected by default; only `gate-enabled`, `check-password` and `session` opt out with `[AllowAnonymous]`. Unauthenticated API calls get `401`/`403` instead of a login redirect. Static files, the SPA fallback and Swagger are middleware and stay reachable
- **Password check** — PBKDF2-SHA256 derivation compared with `CryptographicOperations.FixedTimeEquals` (`LCP.BLL/Helpers/PasswordHasher.cs`); returns `401` when it does not match. Never store or compare a plain-text password
- **Password gate** — `PasswordGate.IsEnabled` (`LCP.BLL/Helpers/PasswordGate.cs`) is the single source of truth for "is a password configured". The fallback policy is `PasswordGateRequirement`, satisfied by an authenticated user or by a disabled gate, so an unlocked UI and an open API always agree. Never disable the gate in the UI alone

## Build & Run

```powershell
dotnet build
dotnet test
dotnet run --project LCP.API
```

Profiles: `http` (port 5107), `https` (port 7162) — see `Properties/launchSettings.json`.

Swagger UI at `/swagger` — development environment only (`ASPNETCORE_ENVIRONMENT=Development`); returns 404 in production.

## Package Dependencies

- `Microsoft.AspNetCore.OpenApi` 9.0.6 (LCP.API)
- `Swashbuckle.AspNetCore` 7.3.1 (LCP.API)
- `Serilog.AspNetCore` 9.0.0 (LCP.API)
- `Serilog.Sinks.File` 6.0.0 (LCP.API — declared but not used in code; console-only)
- `Microsoft.Extensions.Options` 9.0.3 (LCP.DAL)
- `Microsoft.Extensions.Logging.Abstractions` 9.0.3 (LCP.BLL)
- `NReco.VideoConverter` 1.2.1 (LCP.BLL — bundles ffmpeg/ffprobe binaries)
- `xunit` 2.9.2, `xunit.runner.visualstudio` 2.8.2, `Microsoft.NET.Test.Sdk` 17.12.0, `coverlet.collector` 6.0.2 (LCP.Tests)

## Project References

```
LCP.API   → LCP.BLL, LCP.DAL
LCP.BLL   → LCP.DAL, LCP.Domain
LCP.DAL   → LCP.Domain
LCP.Domain → (none)
LCP.Tests → LCP.BLL, LCP.DAL, LCP.Domain
```

## Service and Repository Layer Overview

### DAL Interfaces (`LCP.DAL/Interfaces/`)

| Interface | Methods |
|---|---|
| `IVideoRepository` | `GetSnapshotAsync()` → shared read-only snapshot, `GetByIdAsync(id)`, `GetByCollectionIdAsync(id)`, `GetAllCollectionIdsAsync()` → List&lt;(string Id, int Count)&gt;, `SaveAllAsync(videos)`, `MutateAsync&lt;T&gt;(Func&lt;List&lt;VideoMetadata&gt;, (bool Changed, T Result)&gt;)` — atomic read-modify-write, `InvalidateCacheAsync()` |
| `ITagRepository` | `GetAllAsync()`, `AddAsync(tag)`, `RemoveAsync(tag)` |
| `ISettingsRepository` | `GetAsync()`, `UpdateAsync(settings)` |
| `IWatchRecordRepository` | `AppendAsync(record)`, `GetAllAsync()` |

### BLL Interfaces (`LCP.BLL/Interfaces/`)

| Interface | Methods |
|---|---|
| `IVideoService` | `GetAllAsync(search?)`, `GetPagedAsync(page, pageSize, tags?, productionInfo?, search?)`, `GetByIdAsync(id)`, `GetByCollectionIdAsync(id, page, pageSize)`, `GetAllCollectionIdsAsync(page, pageSize)`, `UpdateAsync(id, request)`, `ResolveFilePathAsync(id)`, `RegenerateSlicesAsync(id)`, `GetSimilarAsync(id, page, pageSize)` |
| `ITagService` | `GetAllAsync()`, `AddAsync(tag)`, `RemoveAsync(tag)`, `ExistsAllAsync(tags)` — validates all tags exist in master list |
| `ISettingsService` | `GetAsync()`, `UpdateAsync(settings)` |
| `IWatchRecordService` | `RecordAsync(videoId, nameEn, segments)` — normalizes and appends; no-op when nothing survives |
| `ICompilationService` | `BuildAsync(rebuild)` → `CompilationDto?`, `GetData(id)` → stored MP4 bytes or null |
| `IVideoProcessingService` | `ProbeDuration(path)`, `ExtractFrame(path, timecode, ct = default)`, `GeneratePreview(path, resolution, slices, ct = default)`, `GenerateCompilation(clips, width, height)` |
| `IThumbnailService` | `GetIdentityAsync(videoId, timecode = null)` — version only, no generation, `GetThumbnailAsync(videoId, timecode = null, ct = default)` — cached, null timecode means the stored one, `InvalidateCache(videoId)` — clears every timecode by key prefix, `ClearAllCache()` |
| `IPreviewService` | `GetIdentityAsync(videoId, resolution)` — version only, no generation, `GetPreviewAsync(videoId, resolution, ct = default)` — cached, `InvalidateCache(videoId)` — clears all resolutions, `ClearAllCache()` |
| `ISmartGroupingService` | `GroupVideosAsync()` |
