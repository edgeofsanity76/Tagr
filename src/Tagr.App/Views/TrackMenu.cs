using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Tagr.App.ViewModels;
using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.App.Views;

/// <summary>
/// Right-click menu for track lists: Play, Add to playlist, Look up tags, Edit tags, Analyse again, Show in Explorer,
/// and Remove (on playlists). Works on the selected rows; right-clicking a row that isn't selected selects it.
/// </summary>
internal static class TrackMenu
{
    /// <param name="track">Gets the song for a row.</param>
    /// <param name="remove">Removes rows from a playlist; null where that doesn't apply.</param>
    public static void Attach(ListViewBase list, Func<object, TrackFile?> track, Action<IReadOnlyList<object>>? remove = null)
    {
        list.ContextRequested += (_, e) =>
        {
            var item = Row(e.OriginalSource as DependencyObject, list);
            if (item is null) return;
            var rows = Selection(list, item);
            var tracks = rows.Select(track).OfType<TrackFile>().ToList();
            if (tracks.Count == 0) return;

            var menu = Build(list.XamlRoot, tracks, remove is null ? null : () => remove(rows));
            var options = new FlyoutShowOptions();
            if (e.TryGetPosition(list, out var point)) options.Position = point;
            menu.ShowAt(list, options);
            e.Handled = true;
        };
    }

    private static object? Row(DependencyObject? source, ListViewBase list)
    {
        while (source is not null && source != list)
        {
            if (source is SelectorItem { Content: { } content }) return content;
            source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    /// <summary>The selected rows if the clicked one is among them, otherwise just the clicked one.</summary>
    private static IReadOnlyList<object> Selection(ListViewBase list, object clicked)
    {
        if (list.SelectionMode is ListViewSelectionMode.Extended or ListViewSelectionMode.Multiple && list.SelectedItems.Contains(clicked))
            return list.SelectedItems.ToList();
        if (list.SelectionMode != ListViewSelectionMode.None) list.SelectedItem = clicked;
        return [clicked];
    }

    private static MenuFlyout Build(XamlRoot root, List<TrackFile> tracks, Action? remove)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Play", "", () => App.Player.Play(tracks.Select(PlayerItem.From).ToList())));

        var add = new MenuFlyoutSubItem { Text = "Add to playlist", Icon = new FontIcon { Glyph = "" } };
        add.Items.Add(Item("New playlist…", "", async () => await NewPlaylistAsync(root, tracks)));
        var saved = App.ManualPlaylists.SavedPlaylists;
        if (saved.Count > 0) add.Items.Add(new MenuFlyoutSeparator());
        foreach (var p in saved)
            add.Items.Add(Item(p.Name, "", async () => await App.ManualPlaylists.AddToSavedAsync(p, tracks)));
        menu.Items.Add(add);

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Look up tags", "", async () =>
        {
            App.MainWindow?.ShowPage("review");
            await App.Review.MatchAsync(tracks);
        }));
        menu.Items.Add(Item("Edit tags…", "", async () => await EditAsync(root, tracks)));
        menu.Items.Add(Item("Analyse again", "", () => App.AnalysisService.Reanalyse(tracks.Select(t => t.Path).ToList())));
        menu.Items.Add(Item("Show in Explorer", "", () =>
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{tracks[0].Path}\"")));

        if (remove is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item("Remove from playlist", "", remove));
        }
        return menu;
    }

    private static async Task NewPlaylistAsync(XamlRoot root, List<TrackFile> tracks)
    {
        var box = new TextBox { PlaceholderText = "Name" };
        var dialog = new ContentDialog
        {
            Title = "New playlist",
            Content = box,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        App.ManualPlaylists.New(box.Text);
        App.ManualPlaylists.Add(tracks);
    }

    /// <summary>Edit tags for one or more songs. With several songs, fields left blank are kept as they are.</summary>
    private static async Task EditAsync(XamlRoot root, List<TrackFile> tracks)
    {
        string? Common(Func<TagData, string?> get)
        {
            var values = tracks.Select(t => get(t.Current) ?? "").Distinct().ToList();
            return values.Count == 1 ? values[0] : null;
        }

        var many = tracks.Count > 1;
        TextBox Field(string header, Func<TagData, string?> get) => new()
        {
            Header = header,
            Text = Common(get) ?? "",
            PlaceholderText = many && Common(get) is null ? "Different values" : "",
        };

        var title = Field("Title", t => t.Title);
        var artist = Field("Artist", t => t.Artist);
        var album = Field("Album", t => t.Album);
        var albumArtist = Field("Album artist", t => t.AlbumArtist);
        var year = Field("Year", t => t.Year?.ToString());
        var genre = Field("Genre", t => t.Genre);
        var number = Field("Track", t => t.TrackNumber?.ToString());

        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        if (!many) panel.Children.Add(title);
        panel.Children.Add(artist);
        panel.Children.Add(album);
        panel.Children.Add(albumArtist);
        panel.Children.Add(year);
        panel.Children.Add(genre);
        if (!many) panel.Children.Add(number);

        var dialog = new ContentDialog
        {
            Title = many ? $"Edit {tracks.Count:N0} songs" : "Edit tags",
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        // A field is written only if it was changed from what the dialog showed.
        string? Changed(TextBox box, Func<TagData, string?> get) =>
            box.Text.Trim() == (Common(get) ?? "") ? null : box.Text.Trim();

        static uint? Number(string text) => uint.TryParse(text, out var n) && n > 0 ? n : null;
        static string? Text(string text) => text.Length == 0 ? null : text;

        var updates = tracks.Select(t =>
        {
            var target = t.Current;
            if (!many && Changed(title, x => x.Title) is { } ti) target = target with { Title = Text(ti) };
            if (Changed(artist, x => x.Artist) is { } ar) target = target with { Artist = Text(ar) };
            if (Changed(album, x => x.Album) is { } al) target = target with { Album = Text(al) };
            if (Changed(albumArtist, x => x.AlbumArtist) is { } aa) target = target with { AlbumArtist = Text(aa) };
            if (Changed(year, x => x.Year?.ToString()) is { } y) target = target with { Year = Number(y) };
            if (Changed(genre, x => x.Genre) is { } g) target = target with { Genre = Text(g) };
            if (!many && Changed(number, x => x.TrackNumber?.ToString()) is { } n) target = target with { TrackNumber = Number(n) };
            return new TagUpdate(t, target);
        }).ToList();
        await App.Review.WriteAsync(updates);
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action click)
    {
        var item = new MenuFlyoutItem { Text = text };
        if (glyph.Length > 0) item.Icon = new FontIcon { Glyph = glyph };
        item.Click += (_, _) => click();
        return item;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Func<Task> click) => Item(text, glyph, () => { _ = click(); });
}
