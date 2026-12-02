using System.Collections.Specialized;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;

namespace Tagr.App.Views;

/// <summary>
/// Filters a playlist's song list as you type (title, artist, album, genre or year). While a search is on, the list
/// shows only the matches and can't be reordered by dragging; clearing the search shows the whole playlist again.
/// </summary>
internal sealed class SongSearch
{
    private readonly ListView _songs;
    private readonly PlaylistEditorViewModel _vm;
    private readonly TextBlock? _count;
    private string _text = "";

    public SongSearch(ListView songs, PlaylistEditorViewModel vm, TextBlock? count = null)
    {
        _songs = songs;
        _vm = vm;
        _count = count;
        _vm.Rows.CollectionChanged += (_, _) => { if (_text.Length > 0) Apply(); };
    }

    public void Search(string text)
    {
        _text = (text ?? "").Trim();
        Apply();
    }

    private void Apply()
    {
        if (_text.Length == 0)
        {
            if (!ReferenceEquals(_songs.ItemsSource, _vm.Rows)) _songs.ItemsSource = _vm.Rows;
            _songs.CanReorderItems = true;
            if (_count is not null) _count.Text = "";
            return;
        }
        var words = _text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = _vm.Rows.Where(r =>
        {
            var tags = r.Track.Track.Current;
            var text = $"{r.Title} {r.Artist} {tags.Album} {tags.Genre} {r.Year}";
            return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        }).ToList();
        _songs.ItemsSource = matches;
        _songs.CanReorderItems = false; // reordering a filtered view would be confusing
        if (_count is not null) _count.Text = $"{matches.Count:N0} of {_vm.Rows.Count:N0}";
    }
}
