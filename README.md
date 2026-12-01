# Tagr

Tagr tidies an MP3 library on Windows and gets it ready for DJing.

- **Fix tags**: looks every song up online and makes titles, artists, albums, years and genres consistent.
- **Analyze**: finds each song's BPM, beat grid, key, waveform and a popularity rating.
- **Playlists**: build playlists by hand, or let Tagr make one for an event, an age group, a length or a USB stick size.
- **USB export**: write playlists to a USB stick that DJ players read directly, with waveforms, beat grids and cover art. No other software needed.

## Download

Get `Tagr-<version>-win-x64.zip` from the [latest release](../../releases/latest), unzip it anywhere and run `Tagr.exe`. Nothing else needs installing. Each download has a `.sha256` file if you want to check it.

Needs Windows 10 (1809) or later.

## Quick start

1. **Library**: press **Add folder** and choose your music folders.
2. **Analyze & Tag**: press **Scan** to look the songs up, check the suggested changes, then apply them. **Undo** puts the files back as they were.
3. **Playlists** or **Smart playlist**: make a playlist, then export it to a USB stick or a folder, or save it as M3U or Rekordbox XML.
4. Right-click any song for more: play, analyze, edit its beat grid, add it to a playlist.

Settings, analysis results and undo history are kept in `%LocalAppData%\Tagr`.

## Building

Needs the .NET 10 SDK.

```powershell
dotnet test tests/Tagr.Core.Tests
dotnet run --project src/Tagr.App -p:Platform=x64
```

- `src/Tagr.Core`: everything except the UI (scanning, matching, analysis, playlists, USB export), with tests in `tests/Tagr.Core.Tests`.
- `src/Tagr.App`: the WinUI 3 app.

## Releasing

Tag a commit and push the tag:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

The [Release workflow](.github/workflows/release.yml) tests, builds and zips Tagr, then publishes a GitHub release. The base version for local builds is in `Directory.Build.props`.
