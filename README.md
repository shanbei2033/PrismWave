<div align="center">
  <h1>PrismWave</h1>
  <img src="assets/logo.png" alt="logo" width="128">
  <br>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPLv3-blue" alt="License"></a>
  <a href="https://github.com/shanbei2033/PrismWave/releases"><img src="https://img.shields.io/badge/release-v2.7.1-blue" alt="Release"></a>
  <a href="https://dotnet.microsoft.com"><img src="https://img.shields.io/badge/.NET-10-blue" alt=".NET"></a>
  <a href="https://avaloniaui.net"><img src="https://img.shields.io/badge/Avalonia-11-blueviolet" alt="Avalonia"></a>
</div>

[中文说明](./README_zh.md)

PrismWave is a cross-platform music player built with **Avalonia 11 + Skia on .NET 10**, currently targeting Windows.
It features real local library management, online recommendations, an immersive full-screen lyrics stage, DSD playback support,
and a shared UI-agnostic core (`PrismWave.Core`) reused across UI frameworks.

## What's new in 2.7.1

All development now takes place on [`main`](https://github.com/shanbei2033/PrismWave/tree/main). Desktop development focuses exclusively on the Avalonia edition; the [`v1.1.2` tag](https://github.com/shanbei2033/PrismWave/tree/v1.1.2) preserves the legacy WinUI 3 history.

- **fix**: Upgraded `UpdateService` fallback discovery so when `api.github.com` returns `HTTP 403` (shared proxy/VPN rate limit), the public `/releases/latest` redirect resolves `PrismWave-Patch-<version>.exe` directly from its official `.sha256` checksum file and `HEAD`/`Range` byte length on trusted GitHub download hosts, keeping one-click in-app incremental updates 100% reliable without API quota limits.

### What's new in 2.7.0

- **feat**: Added Navidrome / Subsonic (OpenSubsonic v1.16.1) remote music library support with full automatic metadata enrichment (HD covers, artist/album identification, bilingual synced lyrics, artist portraits); aligned FullPlay title/controls on one vertical center axis, moved volume into a popover, and added a live `libmpv`-probed matte frosted Audio Quality Badge; rebuilt HITS Live Radio with the cloud-first 4-channel `PRISM-RADIO-V1` engine, frame-driven `HITS` entrance intro, and a FullPlay-unified 3-state UI (flowing `FullPlayBackdrop`, borderless floating channel/schedule drawer with soft-edge fade, in-place fullscreen lyrics mode, and live quality badge); upgraded universal incremental patches to support both in-app `/UPDATE` and manual double-click across minor/major upgrades with obsolete-file cleanup and atomic rollback.
- **fix**: Locked HITS strictly to live broadcast slots (no auto-skip cascade, clear unavailable-source prompt + manual retry), wired LX/JSON backup sources + 210s placeholder duration handling + cross-language NetEase artist/album aliases + per-candidate timeout budgets, fixed HITS auto-start UI dispatcher race and cover placeholder bleed, added a shared global `GdStudioCircuitGuard` (concurrency cap + cross-module 429 cooldown), upgraded Home Trends to 0ms dual-CDN (`cdn.jsdelivr.net` + `fastly.jsdelivr.net`) racing, upgraded automatic cover resolution to China-fast 3-way parallel racing (iTunes + NetEase + QQ) with overseas cover rescue, and hid the Home page vertical scrollbar while preserving scrollbars on all other pages.

### What's new in 2.6.0

- **feat**: Upgraded artwork and Apple iTunes catalog resolution with CDN HD normalization (`ArtworkUrlNormalizer`) and anti-thumbnail cache verification; added bilingual word-synced lyrics (dual-spec TTML Chinese translations, AMLL Static / LunaBeat / Zennmn community databases, Kugou LRC, O(L+T) translation backfill, 8 per-source lyrics toggles, and manual NetEase `MUSIC_U` login); upgraded the Home Trending banner to a multi-cover GPU SkSL fluid backdrop, unified online/local album detail headers with centered progressive-blur hero artwork (`FocusY = 0.50`) and clean track numbering, added direction-aware track-switch animations to the bottom player bar, and added next-track/HITS pre-caching with transparent FullPlay lyrics and queue overlays.
- **fix**: Fixed QQ Music QRC decryption (little-endian non-standard 3DES + bounded Zlib trim) and QQ search (`shc6`/`shc` + batched `POST musicu.fcg`), blocked 30s VIP trial streams in NetEase/GDStudio/`OnlineAudioCache` with VIP-scoped cache keys and split 429 cooldowns, fixed `CoverService` preferring thumbnails over full artwork and NetEase/QQ lyrics parsing edge cases, and fixed the `+118 DIP` bottom gap in right-click context menus, 2nd-level playlist submenus, and popups when Floating Dock is enabled (`DockInset`).

### What's new in 2.5.4

- **feat**: Moved the FullPlay and HITS flowing backdrop to a native GPU SkSL shader with hardware rounded-rect clipping, steady-state fullscreen occlusion culling, and 30 Hz VSync-aligned steady flow (full refresh rate during track crossfades), cutting steady playback CPU by ~70%; redesigned the floating player dock open/close and morph animations with screen-anchored glass caching and cached shadows.
- **fix**: Hardened playlist/online track header sanitization, library scan merge safety, playback buffering and stale-end guards, duplicate-track queue handling, online audio cache validation, and settings backup/recovery.

### What's new in 2.5.3

- Full-screen lyrics blur and fade at the top, bottom and right edges. Long lines also fade on the left as they scroll out of view, keeping the first word clear at the start.
- Scroll or drag to bring the lyrics into focus. Click a line to jump to it, or wait four seconds to return to the current line.
- FullPlay now uses richer background colors and translucent playback controls. Cover art extends across the side edges during the flip animation.

### What's new in 2.5.2

- Improved the FullPlay album-cover turn animation, removed transition and hover shadows, added a continuous rounded physical side edge, and preserved smooth reversal and relayout landing.
- Softened the shared play and pause icon edges in the playback bar and FullPlay.

### What's new in 2.5.1

- Fixed playback failures after upgrading over an older installation. WASAPI shared, WASAPI exclusive and compatibility mode now use the bundled audio engine even if an older copy is still present. You can keep the equalizer enabled.

### Highlights from 2.5.0

- Adjust the global ten-band equalizer in Settings or during full-screen playback. Choose from six presets, save your own or share a preset with a code.
- Enable the floating player dock in Settings. Collapse it for more space and move the pointer back to the bottom edge to bring it up.
- Full-screen playback blends six colors from the cover into a flowing background. HITS radio responds to the music and loads schedules faster.
- Test optional backup sources with a song of your choice. If playback stops unexpectedly, PrismWave tries another source and resumes from the last position when possible.
- Fixed a crash when switching audio outputs during playback. The Windows installer now supports incremental updates for future releases.

## Features

- Local music library scan with folder management (TagLib# metadata, cover fallback)
- Online-first startup: the app opens directly to Home, with online mode
  enabled by default on first launch
- Online Home with a TOP100 trending banner, refreshed recommendations,
  new albums, hot songs, and unified online/local search
  - Schedules and recommendations generated by [prismwave-hits](https://github.com/shanbei2033/prismwave-hits)
- Library / Albums / Artists / Favorites views with drag-to-reorder and
  right-click context menus
- Bottom playback bar + immersive full-screen play page with a self-drawn
  lyrics stage (smooth scrolling, karaoke word-timing reveal, manual browse with auto-return)
- Lyrics: local, online auto-match, online search & cache, word-by-word,
  QQ QRC decode, NetEase YRC
- Playback queue with drag-to-reorder and on-demand online source recovery
- Playback modes: list loop, single repeat, shuffle
- Audio output modes: compatibility, WASAPI shared, WASAPI exclusive (libmpv)
- HITS radio mode: schedule-based online playback with 10 audio providers, cover & lyrics caching, prefetch
- Online songs can be added to library and favorites from search and Home
- Developer mode with live playback logs

## Stack

- Avalonia 11 + FluentAvalonia (UI)
- Skia (custom drawing: lyrics stage, rounded covers)
- C# / .NET 10
- CommunityToolkit.Mvvm
- PrismWave.Core — shared UI-agnostic service layer (audio, lyrics, online providers, persistence)
- libmpv with WASAPI shared/exclusive routing
- TagLib# local metadata reader

## Project layout

```text
PrismWave/
  src/PrismWave.Core/       Shared UI-agnostic services & view models
  src/PrismWave.Avalonia/   Avalonia UI application (main)
  src/PrismWave.WinUI/      Legacy WinUI 3 app (reference)
  tests/                    Core and Avalonia UI regression tests
  native/                   Native libraries (libmpv, BASS/DSD)
  tools/                    Build tools
```

## Run

```powershell
git checkout main
dotnet run --project src/PrismWave.Avalonia/PrismWave.Avalonia.csproj
```

## Build & Test

```powershell
git checkout main
dotnet build src/PrismWave.Avalonia/PrismWave.Avalonia.csproj
dotnet test tests/PrismWave.WinUI.Tests/PrismWave.WinUI.Tests.csproj
dotnet test tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj
```

## Latest release: v2.7.1 (Avalonia edition)

Download the Windows x64 installer or single universal patch from the [v2.7.1 release page](https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1).
The full installer (`PrismWave-Setup-2.7.1.exe`) includes the .NET 10 runtime and audio components, and retains the 1.x installer identity for upgrades.
Every release ships a single universal incremental patch (`PrismWave-Patch-2.7.1.exe`, based on the `2.5.0` runtime baseline) compatible with every installed Windows x64 version `2.5.0`–`2.7.0` (one-click in-app updates for `2.6.0+` clients — now immune to GitHub API `403` rate limits from `2.7.1+` — and direct manual double-click upgrade for `2.5.0+` clients, with obsolete-file cleanup and atomic rollback). For a new installation or an upgrade from `2.4.0` or earlier, use the full installer.
See the [release notes](docs/releases/v2.7.1.md) for the full list of changes.

## Building the installer locally

Install the .NET 10 SDK and Inno Setup 6, then run the following command.

```powershell
.\tools\build_installer.ps1
```

The script writes the full installer, a single universal patch (`PrismWave-Patch-<version>.exe`) shared across all compatible releases, and their SHA-256 checksums to `artifacts/release-v<version>/`. Keep the original release payloads and [verify coverage](docs/qa/2026-12-16-performance-updates.md#后续发布) before publishing.

## Audio notes

Playback uses libmpv directly with WASAPI routing.

Available output modes on Windows:

- Compatibility
- WASAPI Shared
- WASAPI Exclusive

## Acknowledgements

- [QQMusicDecoder](https://github.com/WXRIW/QQMusicDecoder): helped confirm the QQ `QRC` word-timing lyrics pipeline, especially the decryption and decompression steps required before parsing.
- [LDDC](https://github.com/chenmozhijin/LDDC): valuable reference for word-timing / synced lyrics format details, parsing tolerance, and edge cases.

## License

GPL-3.0
