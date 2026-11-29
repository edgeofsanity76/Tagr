# Tagr

An MP3 library metadata tagging app for Windows. Tagr scans your music folder, looks each song up online, and makes the tags (title, artist, album, year, genre, track number) correct and consistent across the whole library.

Built with C# on .NET 10 and WinUI 3.

## Status

| Step | What | State |
| --- | --- | --- |
| 1 | App shell, parallel library scanner, provider settings, CI build | Done |
| 2 | Matching engine: look up every track, score matches, ask when unsure | Done |
| 3 | Review current vs proposed tags, write with Overwrite / Fill in, undo log | Done |
| 4 | Polish: genre fallback, more providers, persisted window state | Planned |
| 5 | Playlist export: Rekordbox XML and M3U | Planned |
| 6 | Optional: write a Rekordbox USB stick directly (export.pdb), no Rekordbox needed | Investigating |

## Using it

1. **Library**: press **Add folder** for each folder that holds music (remove one with its ×). Tagr scans them all in parallel and flags tracks with missing tags. Folders are remembered.
2. **Match & update**: choose a **Library** (one folder or all of them) and press **Look up tracks**. Each song is searched by its tags, or by its file name when the tags are empty.
   - **Ready to update**: one confident match. These are ticked for you.
   - **Needs your decision**: matches disagree (for example the same song on an album and a compilation with different years) or the match is weak. Pick the right one from the drop-down.
   - **No match**: nothing close was found.
   - Results appear as each track is looked up. Click the Artist, Album, Year, Genre or Status heading (or use **Group by**) to group the list.
   - Click any Title, Artist, Album, Year or Genre cell to type a value yourself. Typed values win over the match and tick the row. Nothing is written until **Apply**.
   - Filter by tag: choose a tag (or Any tag), then *contains*, *is*, *is empty* or *is not empty*. **Accept all** and **Clear all** only affect the tracks shown.
3. Choose **Update** (fill in missing tags only) or **Overwrite** (replace existing tags), then press **Apply**. Nothing is written before that.
4. **Undo last update** puts the files back as they were. Undo history is kept in `%LocalAppData%\Tagr\undo`.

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
