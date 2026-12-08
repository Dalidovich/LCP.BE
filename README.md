# LCP.BE — Local Cinema Player (Backend)

> **This repository is the backend only — one part of the Local Cinema Player application.** The application consists of two separate repositories that work together: this one (LCP.BE, .NET REST API) and [LCP.FE](https://github.com/anomalyco/LCP.FE) (Angular web UI). The user interface shown below lives in LCP.FE; this repository provides the API and media processing behind it.

REST API for serving local video files to [LCP.FE](https://github.com/anomalyco/LCP.FE). Manages video metadata, streaming, thumbnails, previews, and collections — all backed by JSON files on disk (no database required).

ASP.NET Core 9.0 with Clean Architecture.

## Screenshots

> All screenshots are taken against a synthetic demo library — the titles, studios, thumbnails and clips are generated placeholders, not a real collection. The UI itself is implemented in [LCP.FE](https://github.com/anomalyco/LCP.FE).

### Video library

Paginated grid with thumbnails, hover previews, type/collection badges, tags and studios.

![Video library](docs/screenshots/library.png)

### Filtering

Tags and studios are browsable and clickable; active filters live in the URL query string.

![Filtering by tag](docs/screenshots/tag-filter.png)

### Player

HTML5 playback with a similar-videos sidebar, a strip of episodes from the same collection, and the 2x anime speed-up badge.

![Video player](docs/screenshots/player.png)

### Metadata editor

![Video detail](docs/screenshots/video-detail.png)

<details>
<summary>More screens</summary>

**Collections** — grouped browsing with a cover thumbnail and video count.

![Collections](docs/screenshots/collections.png)

**Videos in a collection**

![Videos in a collection](docs/screenshots/collection-videos.png)

**Tags** — master tag list with usage counts.

![Manage tags](docs/screenshots/tags.png)

**Studios** — master studio list with usage counts.

![Manage studios](docs/screenshots/studios.png)

**Settings** — theme, playback and cache options, backup export/import.

![Settings](docs/screenshots/settings.png)

**Add video** — upload a file into the library.

![Add video](docs/screenshots/add-video.png)

**Password gate** — app-level protection, enforced by the backend.

![Password gate](docs/screenshots/password-gate.png)

</details>

## Quick Start

```bash
dotnet build
dotnet run --project LCP.API
```

API available at `http://localhost:5107`. Swagger UI at `/swagger`.

## Configuration

Edit `LCP.API/appsettings.json`:

```json
{
  "LibrarySettings": {
    "LibraryRootPath": "D:\\Media",
    "Password": "",
    "SmartVideoGrouping": false
  }
}
```

| Setting | Description |
|---|---|
| `LibraryRootPath` | Root directory containing your video files |
| `Password` | Optional password for frontend auth gate (plain-text) |
| `SmartVideoGrouping` | Auto-group videos into collections by filename pattern |

## Architecture

```
LCP.API      → Presentation (controllers, middleware, background services)
LCP.BLL      → Business logic (services, DTOs, helpers)
LCP.DAL      → Data access (JSON file repositories)
LCP.Domain   → Entities (VideoMetadata, SiteSettings, VideoType)
```

Dependency flow: `API → BLL → DAL → Domain` (no reverse dependencies).

## API Endpoints

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/videos/paged` | Paginated video list with tag/type/search filtering |
| `GET` | `/api/videos/random` | Random video |
| `GET` | `/api/videos/{id}` | Single video |
| `PATCH` | `/api/videos/{id}` | Update metadata (partial update) |
| `POST` | `/api/videos/new` | Upload a video file |
| `GET` | `/api/videos/{id}/stream` | Stream video (Range request support) |
| `GET` | `/api/videos/{id}/thumbnail` | JPEG thumbnail (ETag/304) |
| `GET` | `/api/videos/{id}/preview` | 25s MP4 preview clip (144p/360p) |
| `GET` | `/api/videos/{id}/similar` | Similar videos by tag overlap |
| `POST` | `/api/videos/{id}/regenerate-slices` | Randomize preview slices |
| `GET` | `/api/collections` | List collections with video counts |
| `GET` | `/api/collections/{id}/videos` | Videos in a collection |
| `GET` | `/api/tags` | List master tags |
| `POST` | `/api/tags` | Add a tag |
| `DELETE` | `/api/tags/{tag}` | Remove a tag (strips from all videos) |
| `GET` | `/api/production-info` | List studios |
| `POST` | `/api/production-info` | Add a studio |
| `DELETE` | `/api/production-info/{studio}` | Remove a studio |
| `GET` | `/api/settings` | Get site settings |
| `PUT` | `/api/settings` | Update site settings |
| `POST` | `/api/settings/check-password` | Validate password |
| `POST` | `/api/most-watched` | Append a watch record (only while Most watched is on) |
| `POST` | `/api/sync` | Trigger library sync |
| `GET` | `/api/system/export` | Download ZIP backup (videos + system files) |
| `POST` | `/api/system/import` | Upload ZIP backup — clears library, extracts videos + system files |
| `POST` | `/api/system/shutdown` | Graceful server shutdown |

## Data Storage

All metadata lives in JSON files under `{LibraryRootPath}/SYSTEMFILES/`:

| File | Content |
|---|---|
| `library.json` | Video metadata array |
| `tags.json` | Master tag list |
| `productionInfo.json` | Studio list |
| `settings.json` | Site settings |
| `mostWatched.json` | Watch log: watched segments of each viewing |

No database or ORM — repositories use in-memory caching with `SemaphoreSlim` for thread safety.

## Features

- **Thumbnail & preview generation** — on-demand via ffmpeg, cached in memory (max 100 entries, FIFO eviction)
- **Warm cache** — optionally pre-generates thumbnails/previews in background on list endpoints
- **Trigram search** — fuzzy matching on video names, not substring comparison
- **Similar videos** — scored by tag overlap with dual-rank interleaving
- **Smart grouping** — auto-assigns collections based on filename patterns
- **Deterministic random sort** — stable shuffle per server start for consistent pagination
- **Streaming** — `PhysicalFile` with range processing for browser seek support
- **Global error handling** — unhandled exceptions return structured JSON error responses
- **Export/Import** — full library backup via ZIP archive (videos + metadata), restorable via import endpoint
- **Most watched log** — optional; appends the watched stretches of every viewing (`MinWatchSegmentSeconds` and longer, default 5 s; whole seconds) to `mostWatched.json`
- **Compilation** — builds one MP4 of the most watched moments from `mostWatched.json` (length from `LibrarySettings:Compilation:MaxDurationSeconds`, default 10 min), kept in memory only

## Build & Run

```powershell
dotnet build
dotnet run --project LCP.API
```

Profiles: `http` (5107), `https` (7162) — see `LCP.API/Properties/launchSettings.json`.

## Single-file EXE build (`build-single-exe.ps1`)

Builds the frontend, bundles it into the API and publishes a self-contained single-file `LCP.API.exe` (Windows x64) with a ready-to-edit `appsettings.json` next to it. The result runs without .NET or Node installed on the target machine.

```powershell
.\build-single-exe.ps1 `
    -LibraryRootPath "D:\Media" `
    -Password "secret" `
    -Port 5107 `
    -OutputDir "C:\Users\you\Downloads\LCP" `
    -Launch
```

| Parameter | Description | Default |
|---|---|---|
| `BackendDir` | Path to the LCP.BE repo (must contain `LCP.API`) | script directory |
| `FrontendDir` | Path to the LCP.FE project | `..\LCP.FE` |
| `LibraryRootPath` | Root directory of the video library | required |
| `Password` | Password gate; hashed into `PasswordHash`/`PasswordSalt`, never stored in plaintext. Empty = gate disabled | `""` |
| `SmartVideoGrouping` | Auto-group videos into collections by filename pattern | `$true` |
| `MaxSyncDeletionRatio` | Fraction of the library a single sync may delete before it aborts | `0.5` |
| `ThumbnailCacheBytes` | Thumbnail cache budget | `67108864` (64 MB) |
| `PreviewCacheBytes` | Preview clip cache budget | `536870912` (512 MB) |
| `FfmpegProbeTimeoutSeconds` | Kill an ffprobe call after this many seconds | `30` |
| `FfmpegConvertTimeoutSeconds` | Kill an ffmpeg conversion after this many seconds | `300` |
| `MaxUploadBytes` | Rejection threshold for a single uploaded file | `68719476736` (64 GB) |
| `MinWatchSegmentSeconds` | Shortest watched stretch written to `mostWatched.json` | `5` |
| `CompilationMaxDurationSeconds` | Maximum compilation length | `600` |
| `CompilationMergeGapSeconds` | Gap between watched stretches still merged into one cluster | `3` |
| `CompilationMinMomentSeconds` | Shortest moment the planner may cut, in source seconds (a sped-up video plays it shorter) | `5` |
| `CompilationMaxMomentSeconds` | Longest moment the planner may cut | `30` |
| `CompilationMaxCandidatesPerCluster` | Candidate moments taken from one cluster | `3` |
| `CompilationMinDistanceSeconds` | Gap kept between two moments picked from the same video | `5` |
| `CompilationMaxCoveragePercent` | Share of a single video the compilation may cover | `0.25` |
| `CompilationMaxCoverageSeconds` | Hard cap on seconds taken from a single video | `120` |
| `CompilationVideoRepeatPenalty` | Score penalty per moment already taken from the same video | `0.5` |
| `CompilationWidth` / `CompilationHeight` | Resolution of the rendered compilation | `1280` / `720` |
| `CorsAllowedOrigins` | Extra browser origins allowed to call the API; unnecessary for the bundled SPA, which is same-origin | `@()` |
| `Port` | HTTP port to listen on | `5107` |
| `ListenAddress` | Bind address (`0.0.0.0` = all interfaces, `127.0.0.1` = local only) | `0.0.0.0` |
| `OutputDir` | Destination folder for the exe + config | `%USERPROFILE%\LCP` |
| `SkipFrontendBuild` | Reuse the existing frontend `dist` instead of rebuilding | `$false` |
| `Launch` | Start the built exe after publishing | `$false` |

Notes:

- `-LibraryRootPath` is mandatory; the script fails fast without it.
- **The script wipes `-OutputDir` before copying artifacts into it.** It refuses to run against a drive root, the user profile, `%SystemRoot%`, `%ProgramFiles%`, or either project directory, so point it at a dedicated folder.
- `-Password` is turned into a PBKDF2-SHA256 hash (100000 iterations, 16-byte salt, 32-byte key) matching `LCP.BLL/Helpers/PasswordHasher`; only the hash and salt reach `appsettings.json`. Rerun the script to change the password.
- Without `-Password` the password gate is **disabled** and every endpoint stays anonymous; combined with a non-loopback `ListenAddress` the script warns that anyone on the LAN can reach the server (including `/api/system/import` and `/api/system/shutdown`).
- `appsettings.Development.json` is deleted from the output, so the published exe never exposes Swagger or the development-only `hash-password` endpoint.
- When run **as Administrator**, the script adds a Windows Firewall inbound rule for TCP `Port` automatically; otherwise it prints the manual `netsh` command. Note that on a **Public** network profile, Windows Firewall blocks inbound traffic for this app regardless, so use a **Private** profile or flip the app rules to Allow.
- After the build the script prints the local and LAN URLs (`http://<ip>:<port>`).
- The single-file exe extracts ffmpeg next to the executable on first use (falling back to `%LOCALAPPDATA%\LCP\ffmpeg` only if the exe folder is not writable), because NReco cannot resolve its bundled tools inside a single-file assembly.

## Dependencies

| Package | Version | Purpose |
|---|---|---|
| NReco.VideoConverter | 1.2.1 | ffmpeg/ffprobe wrapper for thumbnails, previews, streaming |
| Swashbuckle.AspNetCore | 7.3.1 | Swagger UI |
| Serilog.AspNetCore | 9.0.0 | Console logging |
| Microsoft.Extensions.Options | 9.0.3 | Configuration binding |
