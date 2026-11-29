# Tagr

An MP3 library metadata tagging app for Windows. Tagr scans your music folder, looks each song up online, and makes the tags (title, artist, album, year, genre, track number) correct and consistent across the whole library.

Built with C# on .NET 10 and WinUI 3.

## Status

| Step | What | State |
| --- | --- | --- |
| 1 | App shell, parallel library scanner, provider settings, CI build | Done |
| 2 | Matching engine: look up every track, score matches, ask when unsure | Next |
| 3 | Review current vs proposed tags, write with Overwrite / Fill in, undo log | Planned |
| 4 | Polish: genre fallback, more providers, persisted window state | Planned |
| 5 | Playlist export: Rekordbox XML and M3U | Planned |
| 6 | Optional: write a Rekordbox USB stick directly (export.pdb), no Rekordbox needed | Investigating |

## Metadata providers

Chosen in **Settings**. Deezer is the default.

- **Deezer**: fast, no account needed, includes genre and year.
- **MusicBrainz**: most accurate for albums, years and track numbers, but limited to one lookup per second and genre is often missing.

## Running it

Download the latest `Tagr-win-x64` artifact from the [Build workflow](../../actions/workflows/build.yml) runs, unzip it and run `Tagr.exe`. It is self-contained, so nothing else needs installing.

## Building locally

Requires Windows 10 (1809) or later and the .NET 10 SDK.

```powershell
dotnet test tests/Tagr.Core.Tests
dotnet run --project src/Tagr.App -p:Platform=x64
```

## Layout

- `src/Tagr.Core` — scanning, file name parsing, providers, tag merging. No UI, fully testable.
- `src/Tagr.App` — the WinUI 3 app.
- `tests/Tagr.Core.Tests` — unit tests for the core library.
