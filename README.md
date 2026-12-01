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
| 5 | Playlists for events (theme, crowd, play time) with M3U and Rekordbox XML export | Done |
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
3. Choose **Keep** (fill in missing tags only) or **Replace with match** (replaces title, artist and genre; the album, year, album artist and track number a file already has are kept, because matches are often the single or a remaster), then press **Apply**. Nothing is written before that.
4. **Undo last update** puts the files back as they were. Undo history is kept in `%LocalAppData%\Tagr\undo`.
5. **Playlists**: pick a theme (Birthday party, Christmas, Wedding, Halloween, 80s or 90s night, Kids' party, Chill, Summer BBQ, New Year's Eve), who it's for and the play time, then press **Create playlist**.
   - Every theme's words, genres and years can be edited before creating.
   - Crowds favour songs from when they were about 12-25 (for example 45-60 in 2026 favours 1978-2006). A song's year is the earliest found in its tag, album name or folders, so a remaster on "1984. Now That's What I Call Music! 2" counts as 1984.
   - With popularity on, Tagr checks how popular the likely songs are on Deezer (and whether they have explicit lyrics). Results are cached in `%LocalAppData%\Tagr\popularity.json`.
   - Songs only come from your library. The same song on several compilations is used once, and the same artist never plays twice in a row. Drag to reorder, remove songs, or **Shuffle again**.
   - **Save M3U** (UTF-8 .m3u8 with lengths, for most players and DJ software) or **Save for Rekordbox** (rekordbox XML: Preferences > Advanced > Database > Imported Library).

## Metadata providers

Chosen in **Settings**. Deezer is the default.

- **Deezer**: fast, no account needed, includes genre and year.
- **MusicBrainz**: most accurate for albums, years and track numbers, but limited to one lookup per second and genre is often missing.

## Running it

Download `Tagr-<version>-win-x64.zip` from the [latest release](../../releases/latest) (or a `Tagr-win-x64` artifact from the [Build workflow](../../actions/workflows/build.yml) runs), unzip it anywhere and run `Tagr.exe`. It is self-contained and portable, so nothing else needs installing. Each zip has a `.sha256` file to check the download.

## Building locally

Requires Windows 10 (1809) or later and the .NET 10 SDK.

```powershell
dotnet test tests/Tagr.Core.Tests
dotnet run --project src/Tagr.App -p:Platform=x64
```

## Releasing

The base version is in `Directory.Build.props` (local builds show it as `0.9.0-dev+<commit>`). To release, tag the commit and push the tag:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

The [Release workflow](.github/workflows/release.yml) runs the tests, publishes self-contained builds for x64 (and ARM64) with the version from the tag, zips them with SHA-256 checksums and creates the GitHub release with generated notes. It can also be run by hand from the Actions tab with a version number.

## Layout

- `src/Tagr.Core` — scanning, file name parsing, providers, tag merging. No UI, fully testable.
- `src/Tagr.App` — the WinUI 3 app.
- `tests/Tagr.Core.Tests` — unit tests for the core library.
