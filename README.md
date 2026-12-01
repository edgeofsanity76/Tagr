# Tagr

Tagr is a Windows app for DJs that fixes the tags on your MP3s, analyzes BPM, key and waveforms, builds playlists, and exports them to a USB stick for Pioneer DJ players. You don't need Rekordbox.

## Download

Get `Tagr-<version>-win-x64.zip` from the [latest release](../../releases/latest), unzip it anywhere and run `Tagr.exe`. You don't need to install anything else.

## What it does

- **Library**: add your music folders, then browse, sort and filter songs, or switch to album tiles.
- **Analyze & Tag**:
  - **Scan** looks each song up online (Deezer by default) and corrects the title, artist, album, year and genre, using the earliest release year.
  - **Analyze** works out BPM, key, beat grid, waveform and a popularity star rating.
  - Undo reverses any update.
- **Playlists**: make your own playlists, or use **Smart playlist** to build one for an event (theme, crowd age, length, or size so it fits on a stick).
- **Export**: copy to a folder, save as M3U or Rekordbox XML, or write a Rekordbox USB stick with waveforms, beat grids and cover art.
- **Beat grid editor**: fix grids by hand. Right-click songs and choose Beat grid > Edit.

## Build it yourself

You need Windows 10 or later and the .NET 10 SDK.

```powershell
dotnet test tests/Tagr.Core.Tests
dotnet run --project src/Tagr.App -p:Platform=x64
```

## Release

```powershell
git tag v1.0.0
git push origin v1.0.0
```

The [release workflow](.github/workflows/release.yml) builds the app, runs the tests and publishes the zip to GitHub Releases.
