# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

osu-sync keeps osu!lazer and osu!stable in sync (beatmaps, replays, scores, collections, skins). It ships as one self-contained file: an Avalonia tray app for Linux and Windows. `docs/sync-rules.md` (Traditional Chinese) is the spec for user-visible sync rules. Keep it current when behavior changes. `README.md` is a short user guide (intro, requirements, how to use, with screenshots in `docs/images/`), so keep technical detail out of it.

## Commands

Needs the .NET 10 SDK.

```bash
dotnet test osu-sync.slnx
dotnet test osu-sync.slnx --filter "FullyQualifiedName~StableDbTests.CollectionDbRoundTrip"   # one test
dotnet run --project src/OsuSync.App                                                          # GUI; --tray starts minimized
dotnet run --project spike -- <lazer> <stable> <data-dir> true|false true|false   # CLI sync pass; last two = lazer/stable running
dotnet publish src/OsuSync.App -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist/linux-x64
```

Use `-r win-x64` to cross-build the Windows exe on Linux. After a change the user runs, publish both RIDs to a scratch folder, then copy each file into `dist/<rid>/` under a temporary name and `mv` it over the old one: the user may have the old one running. Build output does not go in the repo: `Directory.Build.props` sends it to `~/.cache/osu-sync/build/<project>/` (on Windows, `%LOCALAPPDATA%/osu-sync-build`), because the repo sits on an ntfs-3g share.

## Layout

- `src/OsuSync.Core`: all sync logic. It references `ppy.osu.Game` and the four ruleset packages, so it can use lazer's own realm models, importers and decoders.
- `src/OsuSync.App`: the Avalonia UI, built in code with no XAML: `MainWindow`, the first-use `Wizard`, `SkinChooser`, and `Look` for styling. The tray icon is drawn at runtime, so there are no image assets. User-visible strings (UI, status, activity log) are written as `L.T("繁中", "简中", "English")` (`Core/Lang.cs`): the language picked in Settings (`AppConfig.Language`), else the system's. Windows are built in the current language, so a change rebuilds the main window (`App.relocalize`).
- `tests/OsuSync.Tests`: xunit tests of Core. Mostly round-trips of the stable binary formats and collection merging.
- `spike/`: a command-line driver that runs a sync pass without the GUI.

## Architecture

- **`SyncService`** is the background loop. Every few seconds it checks a handful of file timestamps and the game processes. It does not use FileSystemWatcher, because change events are unreliable over ntfs-3g/FUSE. It starts a pass after a debounce, when a game closes, or when asked. Other work that writes game files (dedupe, trash restore) goes through it, so it never overlaps a pass.
- **`SyncEngine`** runs one full pass and also builds the first-sync preview (`FirstSyncPreview`). It calls `LazerToStable`, `StableToLazer` (which builds a `StableToLazerPlan`), `CollectionSync`/`CollectionMerge` and `SkinSync`.
- **Core rule: a game's databases are written only while that game is closed.** If the game is running, the write waits until it closes. If a game opens during a pass, the pass stops writing to it. The one way to reach a running game is `GameFeeder`: it hands a running game a `.osz` on its command line, and only for up to 20 sets.
- **Reading lazer**: `LazerSnapshot` opens a *copy* of `client.realm`. Never use `RealmAccess` to read: its constructor purges pending deletions and cleans the file store. Writes go through lazer's own importers. lazer stores files by SHA256 under `files/a/ab/…`.
- **Schema pin**: `OsuVersion` in `src/OsuSync.Core/OsuSync.Core.csproj` must match the realm schema of the user's lazer, or the library would migrate `client.realm`. On a mismatch, `SchemaMismatchException` puts the tool in read-only mode. Bump the version only on purpose.
- **Ownership**: `SyncState` records everything the tool created on each side, with one state per lazer+stable folder pair. The tool deletes only things it created, and it never re-syncs pairs that already exist on both sides, so a deletion on one side is not undone from the other. Deleted items go to `Trash` (`<game>/osu-sync-trash/<timestamp>/…`, kept 7 days). Each database is backed up before it is rewritten (`osu-sync-trash/backup`, newest 5 kept).
- **Stable formats**: `Stable/StableDb.cs` reads and writes `osu!.db`, `scores.db` and `collection.db` byte-exactly. Tests check this with read→write round-trips.
- **File sharing**: `Linker` picks reflink, then hardlink, then copy. NTFS allows 1000 links per file. Skin files never use hardlinks (reflink or copy only), so editing a file in one game can't change the other game's copy.
- `App`'s publish step drops the game-only payload that `ppy.osu.Game` pulls in (resources, ffmpeg, bass, SDL…) with the `UnusedGamePayload` regex. Sync works without these files. If a newly used API needs one of them, update the regex.
- `Program` uses a per-user named pipe for single instance: a second launch shows the first instance's window and exits, because two instances would write the same databases.

## Conventions

- Comments explain *why*. Known limitations are marked `// shortcut: <limit>, <when to upgrade>`.
- Commit subjects are one imperative sentence describing the user-visible behavior, with no prefix.

## README screenshots

`docs/images/*.png` are taken by `tools/docshots/run.sh` (not part of `osu-sync.slnx`). Use it and nothing else, and always retake all eight at once, so every picture comes from the same data and the numbers agree from page to page (599 maps in "ready" must be 599 in "progress" and "done").

- The script copies both games with `cp -a --reflink=always` into a temporary folder in `~`, runs the real `Wizard` and `MainWindow` with Avalonia.Headless on the copy (`OSU_SYNC_DATA` points at a temporary data folder), saves the PNGs at 2× into `docs/images`, and deletes the copy. The real game folders are only read. It needs a reflink filesystem (btrfs, xfs).
- Before the windows open, it makes differences on the copy, so the counts are not zero: 600 sets removed from stable, 6 marked deleted in lazer, a png changed in 3 skins both games have.
- UI language is forced to `zh-Hant`. Test paths are shown as `~/.local/share/osu` and `~/.local/share/osu-wine/osu!`, so the user's name never appears.
- After it runs, look at every PNG before committing. Check that the counts agree between pages, that no picture catches a page mid cross-fade, and that no red error text shows.
- If it prints a sync error, that is a real bug in the app: fix the app, not the script.
- What it already handles, in case you change it:
  - Headless never advances the render clock by itself. `pump` calls `AvaloniaHeadlessPlatform.ForceRenderTimerTick()`, or cross-fades never finish.
  - The sync reports progress in bursts too fast to catch, so the progress shot pins `SyncService.Progress` at half of the phase.
  - Replacing the paths re-runs the folder checks. `snap` writes back only the values those checks changed. Writing back every value would pin inherited colors: tab headers kept the old selection's color.
- If a page changes, update the script's clicks and button texts with it.

## Working with the user

- Reply in Traditional Chinese, including short progress notes between steps. A beatmap set is 「圖譜」, never 「圖組」.
- Once a plan is agreed, keep working through the steps without stopping. Stop only for a decision that is really theirs, ask it, then continue. Commits are approved. Push `main` to origin (a public GitHub repo) when the work is done. Ask before anything else outward-facing, such as a GitHub release.
- When a feature or design is being discussed, ask one question at a time (一題一問), with lettered options and your recommendation. For user-perspective UI review details, decide yourself and report what you decided.
- UI: good-looking, as simple as possible, with a little of osu!lazer's style. For a new screen or flow, show a mockup page by page and get it confirmed before building. Windows are small, so keep lists dense: one line per item.
- Never run `sudo`. Give the user the command and let them run it.
- Never test on the real game folders (`~/.local/share/osu`, `~/.local/share/osu-wine/osu!`) or the real data folder (`~/.local/share/osu-sync`). Test on `cp -a --reflink=always` copies with `OSU_SYNC_DATA` set, test end to end yourself, and delete the copies afterwards.
- `README.md` stays non-technical: intro, requirements, how to use with screenshots. Rules go in `docs/sync-rules.md`.
- Several Claude sessions may work in this checkout at once. Stage only the files you changed (`git add <paths>`, not `git add -A`), or you will commit another session's unfinished work.

