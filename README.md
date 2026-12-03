[![Build](https://github.com/edgeofsanity76/Tagr/actions/workflows/build.yml/badge.svg)](https://github.com/edgeofsanity76/Tagr/actions/workflows/build.yml)

# Contact
dustersevensix on Discord

# Tagr

Tagr is a Windows app for DJs that fixes the tags on your MP3s, analyzes BPM, key and waveforms, builds playlists, and exports them to a USB stick for Pioneer DJ players. You don't need Rekordbox.

![The library](docs/screenshots/library.png)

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
- **Beat grid editor**: fix grids by hand. Right-click songs and choose **Beat grid**.

## How to use it

### 1. Add your music

Open **Library** and click **Add folder**. Tagr reads every MP3 in the folders you add. **Rescan** picks up files you've added or changed outside Tagr.

- Click a column heading to sort by it, and click it again to reverse the order. This works in every list in Tagr.
- Type in **Search** or use **Filters** to narrow the list.
- Switch between **Tracks** and **Albums**. Click an album tile to see its songs.
- Double-click a song to play it. Right-click songs for more: add to a playlist, look up tags, edit tags, analyze, open the beat grid or show the file in Explorer.

![Albums](docs/screenshots/albums.png)

### 2. Fix tags and analyze

Open **Analyze & Tag**.

1. Choose which folders to work on in **Tracks from**. Leave **Only tracks with missing tags** ticked to skip songs that are already tagged.
2. Click **Scan**. Each song is looked up online and the suggested title, artist, album, year and genre appear next to what's in the file. Nothing is written yet.
3. Untick any suggestions you don't want, then click **Apply** to write the tags. **Undo** puts the old tags back.
4. Click **Analyze** to work out BPM, key, beat grid, waveform and a star rating for songs that haven't been analyzed yet. To redo a song, right-click it and choose **Analyze again**.

Use the filter and grouping above the list to work through big scans, and click a column heading to sort.

### 3. Make playlists

Open **Playlists** and click **New**. Add songs with **Add songs**, or right-click songs in the library and choose **Add to playlist**. Drag songs to reorder them. Every change is saved straight away.

- **Search playlists** finds a playlist by name or by a song in it. **Search songs** filters the open playlist.
- Select several playlists (Ctrl or Shift + click) to see their combined size. Each track counts once, even if it's in more than one playlist.
- Right-click a playlist for **New playlist from these…**: filter a playlist by year, genre, artist or rating and save the result as a new playlist. The same menu has **Rename**, **Delete** and the export options.

![Playlists](docs/screenshots/playlists.png)

### 4. Build a smart playlist

Open **Smart playlist** to have Tagr pick songs for you:

- **Theme**, **Words** and **Genres** set the style. **Strictness** sets how closely songs must match.
- **From year** / **To year** and **Crowd** aim the music at an age group. **Rating** sets the lowest star rating.
- **Filters** holds extra conditions on the songs.
- Under **Fill** (scroll down), choose **To a length** for a set playing time, or **A USB stick** to fill a stick. Pick the stick's size, or a stick that's plugged in.
- Click **Create**. Click it again (**Add more songs**) to add to the list, or **Shuffle** to start over. **Save** keeps the playlist along with the settings that made it. Opening it later brings the settings back.

![Smart playlist](docs/screenshots/smart-playlist.png)

### 5. Export

From a playlist's **Export** menu, or by right-clicking one or more playlists:

- **Rekordbox USB**: writes a stick that Pioneer DJ players read directly, with waveforms, beat grids and cover art.
  - **Add to what's on the stick** keeps the library that's already there and copies only the files the stick doesn't have yet. **Replace everything on the stick** starts it again.
  - Tracks shared between playlists are copied once. Before anything is copied, Tagr shows how many files need copying and how much space they take.
  - If a playlist with the same name is already on the stick, you choose to replace it, keep both or skip it.
- **Folder**: copies the songs into a folder.
- **M3U** or **Rekordbox XML**: saves a playlist file, for example to import into Rekordbox.

Progress shows for each playlist and for the whole export, and **Stop** cancels it.

### 6. Fix a beat grid

Right-click songs and choose **Beat grid**. Drag the grid lines left or right to line them up with the beats, or use the **Move grid** buttons and the BPM box. **Metronome** clicks along so you can hear whether the grid is right. **Shortcuts** lists the keyboard controls. Click **Save** when you're done, or **Discard** to throw the changes away.

![Beat grid editor](docs/screenshots/beatgrid.png)

### Settings

- **Tag source**: where Scan looks songs up (Deezer or MusicBrainz).
- **Analysis**: how hard analysis works the PC, whether to analyze while scanning or when a song plays, and detailed analysis.
- **Player (Rekordbox USB)**: the browse categories and sort options the player shows for a Tagr stick, in the order you drag them into. Search is always included, because the player greys out its search button without it.

![Settings](docs/screenshots/settings.png)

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
