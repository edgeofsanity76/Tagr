using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tagr.Core.Models;

namespace Tagr.App.ViewModels;

/// <summary>
/// One album tile in the library: songs with the same album name in the same folder. The cover is read from the first
/// song's embedded picture when the tile first comes into view, decoded small and kept in memory.
/// </summary>
public sealed class AlbumItem : ObservableObject
{
    private const int CoverPixels = 160;
    private static readonly SemaphoreSlim Readers = new(4);
    private static readonly Dictionary<string, ImageSource?> Covers = new(StringComparer.OrdinalIgnoreCase);

    private ImageSource? _cover;
    private bool _loading;

    public AlbumItem(string key, IReadOnlyList<TrackRow> tracks)
    {
        Key = key;
        Tracks = tracks;
        var first = tracks[0].File;
        Title = first.Current.Album ?? "Unknown album";
        var artists = tracks.Select(t => t.File.Current.Artist).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Artist = first.Current.AlbumArtist ?? (artists.Count == 1 ? artists[0]! : artists.Count == 0 ? "" : "Various artists");
        var years = tracks.Select(t => t.File.Current.Year).Where(y => y is > 0).ToList();
        var year = years.Count > 0 ? years.Min()!.Value.ToString() : null;
        Details = year is null ? Count(tracks.Count) : $"{year} · {Count(tracks.Count)}";
    }

    /// <summary>Album name and folder, so compilations with the same name stay apart.</summary>
    public string Key { get; }

    public IReadOnlyList<TrackRow> Tracks { get; }
    public IEnumerable<TrackFile> Files => Tracks.Select(t => t.File);
    public string Title { get; }
    public string Artist { get; }
    public string Details { get; }

    public bool Matches(string filter) =>
        filter.Length == 0
        || Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || Artist.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || Tracks.Any(t => t.Matches(filter));

    /// <summary>The cover art (null until loaded, or when the album has none).</summary>
    public ImageSource? Cover
    {
        get
        {
            if (_cover is null && !_loading) _ = LoadAsync();
            return _cover;
        }
    }

    public bool HasNoCover => _cover is null;

    private async Task LoadAsync()
    {
        _loading = true;
        var path = Tracks[0].File.Path;
        lock (Covers)
        {
            if (Covers.TryGetValue(path, out var known))
            {
                _cover = known;
                return;
            }
        }

        byte[]? data;
        await Readers.WaitAsync();
        try
        {
            data = await Task.Run(() => ReadPicture(path));
        }
        finally
        {
            Readers.Release();
        }

        ImageSource? image = null;
        if (data is { Length: > 0 })
        {
            try
            {
                var bitmap = new BitmapImage { DecodePixelWidth = CoverPixels, DecodePixelType = DecodePixelType.Logical };
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await stream.WriteAsync(data.AsBuffer());
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                image = bitmap;
            }
            catch (Exception ex)
            {
                Diagnostics.Log($"Couldn't show the cover of {path}", ex);
            }
        }
        lock (Covers) Covers[path] = image;
        _cover = image;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasNoCover));
    }

    private static byte[]? ReadPicture(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path, TagLib.ReadStyle.None);
            return file.Tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover)?.Data.Data
                   ?? file.Tag.Pictures.FirstOrDefault()?.Data.Data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            return null;
        }
    }

    private static string Count(int n) => n == 1 ? "1 song" : $"{n:N0} songs";
}
