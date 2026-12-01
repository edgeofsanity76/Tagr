using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Tagr.App.ViewModels;
using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.App.Views;

/// <summary>
/// Right-click menu for track lists: Play, Add to playlist, Look up tags, Edit tags, Analyse, Show in Explorer,
/// and Remove (on playlists). Works on the selected rows; right-clicking a row that isn't selected selects it.
/// </summary>
internal static class TrackMenu
{
    /// <param name="track">Gets the song for a row.</param>
    /// <param name="remove">Removes rows from a playlist; null where that doesn't apply.</param>
    public static void Attach(ListViewBase list, Func<object, TrackFile?> track, Action<IReadOnlyList<object>>? remove = null, bool showInLibrary = true) =>
        Attach(list, r => track(r) is { } t ? [t] : [], remove, showInLibrary);

    /// <param name="tracks">Gets the songs for a row (an album tile has several).</param>
    public static void Attach(ListViewBase list, Func<object, IEnumerable<TrackFile>> tracks, Action<IReadOnlyList<object>>? remove = null, bool showInLibrary = true)
    {
        list.ContextRequested += (_, e) =>
        {
            var item = Row(e.OriginalSource as DependencyObject, list);
            if (item is null) return;
            var rows = Ordered(list, Selection(list, item));
            var songs = rows.SelectMany(tracks).ToList();
            if (songs.Count == 0) return;

            var menu = Build(list.XamlRoot, songs, remove is null ? null : () => remove(rows), showInLibrary);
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
        return new[] { clicked };
    }

    /// <summary>"Create playlist…" then each saved playlist, for the right-click menu and the toolbar.</summary>
    public static void FillAddToPlaylist(IList<MenuFlyoutItemBase> items, XamlRoot root, IReadOnlyList<TrackFile> tracks)
    {
        items.Clear();
        items.Add(Item("Create playlist…", "", async () => await NewPlaylistAsync(root, tracks.ToList()), tracks.Count > 0));
        var saved = App.ManualPlaylists.SavedPlaylists;
        if (saved.Count > 0) items.Add(new MenuFlyoutSeparator());
        foreach (var p in saved)
            items.Add(Item($"{p.Name} · {p.Summary}", "", async () => await App.ManualPlaylists.AddToSavedAsync(p, tracks), tracks.Count > 0));
    }

    private static MenuFlyout Build(XamlRoot root, List<TrackFile> tracks, Action? remove, bool showInLibrary)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Play", "", () => App.Player.Play(tracks.Select(PlayerItem.From).ToList())));

        var add = new MenuFlyoutSubItem { Text = "Add to playlist", Icon = new FontIcon { Glyph = "" } };
        FillAddToPlaylist(add.Items, root, tracks);
        menu.Items.Add(add);
        if (showInLibrary)
            menu.Items.Add(Item("Show in library", "", () =>
            {
                App.MainWindow?.ShowPage("library");
                App.Library.Reveal(tracks.Select(t => t.Path));
            }));

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Look up tags", "", async () =>
        {
            App.MainWindow?.ShowPage("review");
            await App.Review.MatchAsync(tracks);
        }));
        menu.Items.Add(Item("Edit tags…", "", async () => await EditAsync(root, tracks)));
        menu.Items.Add(Item("Analyze", "", () => App.AnalysisService.Reanalyse(tracks.Select(t => t.Path).ToList())));
        menu.Items.Add(Item("Write BPM", "", async () => await App.Review.WriteBpmAsync(tracks)));
        var grid = new MenuFlyoutSubItem { Text = "Beat grid" };
        var paths = tracks.Select(t => t.Path).ToList();
        grid.Items.Add(Item(tracks.Count > 1 ? $"Edit {tracks.Count} grids…" : "Edit…", "", () => new BeatGridWindow(tracks, 0).Activate()));
        grid.Items.Add(new MenuFlyoutSeparator());
        grid.Items.Add(Item("Move half a beat", "", () => BeatGrids.Nudge(paths, null)));
        grid.Items.Add(Item("Bar starts one beat later", "", () => BeatGrids.NudgeBeats(paths, 1)));
        grid.Items.Add(Item("Bar starts one beat earlier", "", () => BeatGrids.NudgeBeats(paths, -1)));
        grid.Items.Add(Item("Earlier 10 ms", "", () => BeatGrids.Nudge(paths, -0.010)));
        grid.Items.Add(Item("Later 10 ms", "", () => BeatGrids.Nudge(paths, 0.010)));
        grid.Items.Add(new MenuFlyoutSeparator());
        grid.Items.Add(Item("Reset", "", () => BeatGrids.Reset(paths)));
        ToolTipService.SetToolTip(grid, "Line the grid up with the kick drum; used when exporting to a Rekordbox USB drive");
        menu.Items.Add(grid);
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
        if (await PlaylistDialog.AskAsync(root, "Create playlist", "Create", "New playlist", "") is not { } answer) return;
        App.ManualPlaylists.New(answer.Name, answer.Description);
        App.ManualPlaylists.Add(tracks);
    }

    /// <summary>Opens the tag editor for the selected rows (the toolbar's Edit tags button).</summary>
    public static async Task EditSelectionAsync(ListViewBase list, Func<object, TrackFile?> track)
    {
        var tracks = Ordered(list, list.SelectedItems.ToList()).Select(track).OfType<TrackFile>().ToList();
        if (tracks.Count > 0) await EditAsync(list.XamlRoot, tracks);
    }

    /// <summary>Rows in list order (the selection is in the order it was clicked).</summary>
    private static List<object> Ordered(ListViewBase list, IEnumerable<object> rows) =>
        rows.OrderBy(r => list.Items.IndexOf(r)).ToList();

    private const string MultipleValues = "(Multiple values)";

    /// <summary>
    /// Edit tags for one or more songs. With several songs, a field that differs shows "(Multiple values)" and is left
    /// alone unless something is typed; "Clear" empties it for every song. Written as one update that Undo reverses.
    /// </summary>
    private static async Task EditAsync(XamlRoot root, List<TrackFile> tracks)
    {
        var many = tracks.Count > 1;
        string? Common(Func<TagData, string?> get)
        {
            var values = tracks.Select(t => get(t.Current) ?? "").Distinct().ToList();
            return values.Count == 1 ? values[0] : null;
        }

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8, MinWidth = 420 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fields = new List<(TextBox Box, CheckBox Clear, Func<TagData, string?> Get, Func<TagData, string?, TagData> Set)>();
        void Field(string name, Func<TagData, string?> get, Func<TagData, string?, TagData> set)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            var common = Common(get);
            var box = new TextBox { Text = common ?? "", PlaceholderText = common is null ? MultipleValues : "" };
            var clear = new CheckBox { Content = "Clear", MinWidth = 0 };
            clear.Checked += (_, _) => { box.Text = ""; box.IsEnabled = false; };
            clear.Unchecked += (_, _) => box.IsEnabled = true;
            Grid.SetRow(label, row); Grid.SetRow(box, row); Grid.SetRow(clear, row);
            Grid.SetColumn(box, 1); Grid.SetColumn(clear, 2);
            grid.Children.Add(label); grid.Children.Add(box); grid.Children.Add(clear);
            fields.Add((box, clear, get, set));
        }

        static uint? Number(string? text) => uint.TryParse(text, out var n) && n > 0 ? n : null;
        if (!many) Field("Title", t => t.Title, (t, v) => t with { Title = v });
        Field("Artist", t => t.Artist, (t, v) => t with { Artist = v });
        Field("Album", t => t.Album, (t, v) => t with { Album = v });
        Field("Album artist", t => t.AlbumArtist, (t, v) => t with { AlbumArtist = v });
        Field("Year", t => t.Year?.ToString(), (t, v) => t with { Year = Number(v) });
        Field("Genre", t => t.Genre, (t, v) => t with { Genre = v });
        if (!many) Field("Track", t => t.TrackNumber?.ToString(), (t, v) => t with { TrackNumber = Number(v) });

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(grid);
        var renumber = new CheckBox { Content = $"Number tracks 1–{tracks.Count} in list order" };
        if (many) panel.Children.Add(renumber);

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

        // A field is written only if it was cleared or changed from what the dialog showed.
        var changes = fields
            .Select(f => (f.Set, Value: f.Clear.IsChecked == true ? "" : f.Box.Text.Trim(), Changed: f.Clear.IsChecked == true || f.Box.Text.Trim() != (Common(f.Get) ?? "")))
            .Where(c => c.Changed)
            .ToList();
        var updates = tracks.Select((t, i) =>
        {
            var target = t.Current;
            foreach (var (set, value, _) in changes) target = set(target, value.Length == 0 ? null : value);
            if (renumber.IsChecked == true) target = target with { TrackNumber = (uint)(i + 1) };
            return new TagUpdate(t, target);
        }).ToList();
        await App.Review.WriteAsync(updates);
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action click, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph.Length > 0) item.Icon = new FontIcon { Glyph = glyph };
        item.Click += (_, _) => click();
        return item;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Func<Task> click, bool enabled = true) => Item(text, glyph, () => { _ = click(); }, enabled);
}
