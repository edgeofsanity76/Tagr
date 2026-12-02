using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.App.ViewModels;
using Tagr.Core.Playlists;

namespace Tagr.App.Views;

/// <summary>Playlist commands shared by the Smart playlist and Playlists pages: play, saved playlists, save and export.</summary>
internal sealed class PlaylistCommands(PlaylistEditorViewModel vm, Func<XamlRoot> root)
{
    public void PlayFrom(int start)
    {
        if (start < 0 || vm.Rows.Count == 0) return;
        App.Player.Play(vm.Rows.Select(r => PlayerItem.From(r.Track.Track)).ToList(), start, isPlaylist: true);
    }

    /// <summary>Fills the Open menu: files, then each saved playlist with Open / Add / Play / Rename / Delete.</summary>
    public void FillOpenMenu(MenuFlyout menu)
    {
        var items = menu.Items;
        items.Clear();
        items.Add(Item("Open file…", "", async (_, _) => await OpenFileAsync(addToCurrent: false)));
        items.Add(Item("Add file…", "", async (_, _) => await OpenFileAsync(addToCurrent: true), vm.HasPlaylist));
        items.Add(Item("Play file…", "", async (_, _) => { if (await PickFileAsync() is { } p) await PlayFileAsync(p); }));

        var saved = vm.SavedPlaylists;
        if (saved.Count > 0) items.Add(new MenuFlyoutSeparator());
        foreach (var p in saved)
        {
            var sub = new MenuFlyoutSubItem { Text = $"{p.Name} · {p.Summary}" };
            sub.Items.Add(Item("Open", "", async (_, _) => await vm.OpenAsync(p.Path, p.Name, addToCurrent: false)));
            sub.Items.Add(Item("Add", "", async (_, _) => await vm.OpenAsync(p.Path, p.Name, addToCurrent: true), vm.HasPlaylist));
            sub.Items.Add(Item("Play", "", async (_, _) => await PlayFileAsync(p.Path)));
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(Item("Rename…", "", async (_, _) => await RenameAsync(p.Name)));
            sub.Items.Add(Item("Delete…", "", async (_, _) => await DeleteAsync(p.Name)));
            items.Add(sub);
        }
    }

    public async Task SaveAsync()
    {
        if (await PlaylistDialog.AskAsync(root(), "Save playlist", "Save", vm.PlaylistName, vm.Description) is not { } answer) return;
        if (vm.IsSaved(answer.Name) && !await ConfirmAsync("Replace playlist?", $"Replace \"{PlaylistStore.SafeName(answer.Name)}\"?", "Replace")) return;
        vm.PlaylistName = answer.Name;
        vm.Description = answer.Description;
        vm.SaveCurrent();
        App.ManualPlaylists.Refresh();
    }

    public async Task RenameToAsync(string name, string newName)
    {
        if (vm.IsSaved(newName) && !string.Equals(PlaylistStore.SafeName(newName), name, StringComparison.Ordinal))
        {
            await ConfirmAsync("Name in use", $"\"{newName}\" already exists.", null);
            return;
        }
        vm.RenameSaved(name, newName);
    }

    public async Task RenameAsync(string name)
    {
        var box = new TextBox { Text = name, SelectionStart = 0, SelectionLength = name.Length };
        var dialog = new ContentDialog
        {
            Title = "Rename",
            Content = box,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root(),
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(box.Text)) return;
        var newName = box.Text.Trim();
        if (vm.IsSaved(newName) && !string.Equals(newName, name, StringComparison.Ordinal))
        {
            await ConfirmAsync("Name in use", $"\"{newName}\" already exists.", null);
            return;
        }
        vm.RenameSaved(name, newName);
    }

    public async Task DeleteAsync(string name)
    {
        if (await ConfirmAsync("Delete playlist?", $"Delete \"{name}\"? Songs are not deleted.", "Delete"))
            vm.DeleteSaved(name);
    }

    private static string Describe(IReadOnlyList<ExportPlaylist> lists)
    {
        var songs = lists.SelectMany(l => l.Tracks).Select(t => t.Track.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var mb = songs.Sum(Tagr.Core.Rekordbox.UsbSize.FileBytes) / (1024.0 * 1024.0);
        var what = lists.Count == 1 ? $"\"{lists[0].Name}\"" : $"{lists.Count:N0} playlists";
        return $"{what}: {songs.Count:N0} songs, {mb:N0} MB";
    }

    /// <param name="lists">Playlists to copy; the one being edited when null.</param>
    public async Task ExportFolderAsync(IReadOnlyList<ExportPlaylist>? lists = null)
    {
        lists ??= vm.CurrentForExport();
        var target = await FolderPickerHelper.PickAsync();
        if (target is null) return;
        var where = lists.Count == 1 ? Path.Combine(target, PlaylistStore.SafeName(lists[0].Name)) : $"{target} (a folder for each playlist)";
        if (await ConfirmAsync("Copy to folder", $"{Describe(lists)}\n{where}", "Copy"))
            await vm.ExportToFolderAsync(target, lists);
    }

    /// <summary>
    /// Exports playlists to a Rekordbox USB drive in one go. When the drive already has a library, the new playlists
    /// are added to it unless the user chooses to replace everything; playlist names already there are asked about.
    /// </summary>
    /// <param name="lists">Playlists to export; the one being edited when null.</param>
    public async Task ExportUsbAsync(IReadOnlyList<ExportPlaylist>? lists = null)
    {
        lists ??= vm.CurrentForExport();
        var drive = await FolderPickerHelper.PickAsync();
        if (drive is null) return;
        var existing = File.Exists(Path.Combine(drive, "PIONEER", "rekordbox", "export.pdb"));
        var options = new Tagr.Core.Rekordbox.UsbExportOptions();
        if (existing)
        {
            vm.SetPreparing($"Reading the library on {drive}…");
            IReadOnlyList<Tagr.Core.Rekordbox.PdbExistingPlaylist> onDrive;
            Tagr.Core.Rekordbox.RekordboxUsbExport.CopyPreview adding;
            try
            {
                onDrive = await Task.Run(() => Tagr.Core.Rekordbox.RekordboxUsbExport.ExistingPlaylists(drive));
                vm.SetPreparing("Working out which songs need copying…");
                adding = await Task.Run(() => Tagr.Core.Rekordbox.RekordboxUsbExport.Preview(drive,
                    lists.Select(l => new Tagr.Core.Rekordbox.UsbPlaylist(l.Name, l.Tracks.Select(t => t.Track).ToList())).ToList(), Tagr.Core.Rekordbox.UsbExportMode.Append));
            }
            finally { vm.SetPreparing(null); }
            if (await AskModeAsync(drive, lists, onDrive, adding) is not { } mode) return;
            options = options with { Mode = mode };
            if (mode == Tagr.Core.Rekordbox.UsbExportMode.Append)
            {
                var clashes = lists.Select(l => l.Name)
                    .Where(n => onDrive.Any(p => !p.IsFolder && string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (clashes.Count > 0)
                {
                    if (await AskConflictsAsync(clashes) is not { } conflicts) return;
                    options = options with { Conflicts = conflicts };
                }
            }
        }
        var usbLists = lists.Select(l => new Tagr.Core.Rekordbox.UsbPlaylist(l.Name, l.Tracks.Select(t => t.Track).ToList())).ToList();
        vm.SetPreparing("Working out which songs need copying…");
        Tagr.Core.Rekordbox.RekordboxUsbExport.CopyPreview preview;
        try { preview = await Task.Run(() => Tagr.Core.Rekordbox.RekordboxUsbExport.Preview(drive, usbLists, options.Mode)); }
        finally { vm.SetPreparing(null); }
        var copyText = $"{preview.Songs:N0} songs: {preview.ToCopy:N0} to copy ({Tagr.Core.Rekordbox.UsbSize.Format(preview.BytesToCopy)})" +
                       (preview.OnStick > 0 ? $", {preview.OnStick:N0} already on the stick" : "") +
                       (preview.SharedOrDuplicate > 0 ? $". {preview.SharedOrDuplicate:N0} are in more than one playlist (or the same song from another album) and are copied once." : ".");
        if (!existing && !await ConfirmAsync("Export to Rekordbox USB", $"{Describe(lists)}\n{drive}\n\n{copyText}", "Export")) return;

        var tracks = lists.SelectMany(l => l.Tracks).ToList();
        long? free = null;
        try { free = new DriveInfo(Path.GetPathRoot(drive)!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        var needed = preview.BytesToCopy;
        if (free is { } f && needed > f && !await ConfirmAsync("Not enough space",
                $"This export needs about {Tagr.Core.Rekordbox.UsbSize.Format(needed)} more on {drive}, which has {Tagr.Core.Rekordbox.UsbSize.Format(f)} free. " +
                "It will stop when the drive is full. Remove some songs, or use a bigger drive.", "Export anyway"))
            return;

        // Songs without a proper analysis get no waveform or a shaky beatgrid on the player: ask first.
        var paths = tracks.Select(r => r.Track.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        vm.SetPreparing("Checking the songs are analyzed…");
        // Analyses already loaded are known straight away; for the rest only check a saved one exists (quick).
        List<string> notAnalysed;
        try { notAnalysed = await Task.Run(() => paths.Where(p => App.AnalysisService.Get(p) is null && !App.Analysis.Has(p)).ToList()); }
        finally { vm.SetPreparing(null); }
        var failed = paths.Where(p => App.AnalysisService.GetState(p).Phase == AnalysisPhase.Failed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = notAnalysed.Where(p => !failed.Contains(p)).ToList();
        // Only songs not analysed yet are asked about. Songs already analysed (even with an estimated BPM) are not
        // analysed again: the result would be the same.
        var problems = missing.Concat(failed).ToList();
        HashSet<string>? skip = null;
        if (problems.Count > 0)
        {
            switch (await AskAboutAnalysisAsync(missing.Count, 0, failed.Count, problems, tracks))
            {
                case AnalysisChoice.Analyse:
                    App.AnalysisService.AnalyseMissing(missing, []);
                    while (App.AnalysisService.IsRunning) await Task.Delay(500);
                    break;
                case AnalysisChoice.Skip:
                    skip = problems.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;
                case AnalysisChoice.Cancel:
                    return;
            }
        }
        var what = lists.Count == 1 ? $"\"{lists[0].Name}\"" : $"{lists.Count} playlists";
        if (await vm.ExportToUsbAsync(drive, lists, options, skip))
            await ConfirmAsync("Export finished", $"{vm.StatusText}\n\nIt's safe to remove the drive now.", null);
        else
            await ConfirmAsync("Export didn't finish", $"{what} weren't added to {drive}.\n\n{vm.StatusText}", null);
    }

    /// <summary>Add to the drive's library (the default) or replace it (confirmed, naming the drive). Null to cancel.</summary>
    private async Task<Tagr.Core.Rekordbox.UsbExportMode?> AskModeAsync(string drive, IReadOnlyList<ExportPlaylist> lists, IReadOnlyList<Tagr.Core.Rekordbox.PdbExistingPlaylist> onDrive,
        Tagr.Core.Rekordbox.RekordboxUsbExport.CopyPreview adding)
    {
        var playlists = onDrive.Count(p => !p.IsFolder);
        var add = new RadioButton { Content = "Add to what's on the stick", IsChecked = true, GroupName = "mode" };
        var replace = new RadioButton { Content = "Replace everything on the stick", GroupName = "mode" };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = Describe(lists), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = $"{drive} already has a Rekordbox library ({playlists:N0} playlist{(playlists == 1 ? "" : "s")}). Adding keeps its playlists and songs, and songs already on the stick aren't copied again.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8,
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"Adding: {adding.Songs:N0} songs, {adding.ToCopy:N0} to copy ({Tagr.Core.Rekordbox.UsbSize.Format(adding.BytesToCopy)}), {adding.OnStick:N0} already on the stick" +
                   (adding.SharedOrDuplicate > 0 ? $"; {adding.SharedOrDuplicate:N0} shared between playlists are copied once." : "."),
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(add);
        panel.Children.Add(replace);
        var dialog = new ContentDialog
        {
            Title = "Export to Rekordbox USB",
            Content = panel,
            PrimaryButtonText = "Export",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root(),
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        if (replace.IsChecked != true) return Tagr.Core.Rekordbox.UsbExportMode.Append;
        return await ConfirmAsync("Replace everything on the stick?",
            $"Everything Rekordbox shows on {drive} ({playlists:N0} playlist{(playlists == 1 ? "" : "s")}, their songs list, analysis and covers) will be replaced by this export. Song files already on the stick are left where they are.",
            "Replace everything")
            ? Tagr.Core.Rekordbox.UsbExportMode.Replace
            : null;
    }

    /// <summary>For each playlist name already on the drive: replace that playlist, keep both, or skip. Null to cancel.</summary>
    private async Task<Dictionary<string, Tagr.Core.Rekordbox.PlaylistConflict>?> AskConflictsAsync(IReadOnlyList<string> names)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "These playlists are already on the stick:", TextWrapping = TextWrapping.Wrap });
        var boxes = new List<(string Name, ComboBox Box)>();
        foreach (var name in names)
        {
            var box = new ComboBox { Header = name, MinWidth = 260, SelectedIndex = 0 };
            box.Items.Add("Replace that playlist");
            box.Items.Add($"Keep both (add as \"{name} 2\")");
            box.Items.Add("Skip");
            box.SelectedIndex = 0;
            boxes.Add((name, box));
            panel.Children.Add(box);
        }
        var dialog = new ContentDialog
        {
            Title = names.Count == 1 ? "Playlist already on the stick" : $"{names.Count} playlists already on the stick",
            Content = new ScrollViewer { MaxHeight = 360, Content = panel },
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root(),
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return boxes.ToDictionary(b => b.Name, b => b.Box.SelectedIndex switch
        {
            1 => Tagr.Core.Rekordbox.PlaylistConflict.KeepBoth,
            2 => Tagr.Core.Rekordbox.PlaylistConflict.Skip,
            _ => Tagr.Core.Rekordbox.PlaylistConflict.Replace,
        }, StringComparer.OrdinalIgnoreCase);
    }

    private enum AnalysisChoice { Analyse, Export, Skip, Cancel }

    private async Task<AnalysisChoice> AskAboutAnalysisAsync(int missing, int estimated, int failed, IReadOnlyList<string> problems, IReadOnlyList<RankedTrack> tracks)
    {
        var parts = new List<string>();
        if (missing > 0) parts.Add($"{missing:N0} not analyzed");
        if (estimated > 0) parts.Add($"{estimated:N0} estimated BPM");
        if (failed > 0) parts.Add($"{failed:N0} failed");
        var names = tracks.Where(r => problems.Contains(r.Track.Path, StringComparer.OrdinalIgnoreCase))
            .Select(r => $"{r.Artist} – {r.Title}").Distinct().Take(300);

        var choice = AnalysisChoice.Cancel;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = string.Join(", ", parts), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new Expander
        {
            Header = "Songs",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer { MaxHeight = 220, Content = new TextBlock { Text = string.Join(Environment.NewLine, names), TextWrapping = TextWrapping.Wrap } },
        });
        var skipLink = new HyperlinkButton { Content = "Skip these songs" };
        panel.Children.Add(skipLink);

        var dialog = new ContentDialog
        {
            Title = $"{problems.Count:N0} songs aren't fully analyzed",
            Content = panel,
            PrimaryButtonText = "Analyze now",
            SecondaryButtonText = "Export anyway",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root(),
        };
        skipLink.Click += (_, _) => { choice = AnalysisChoice.Skip; dialog.Hide(); };
        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => AnalysisChoice.Analyse,
            ContentDialogResult.Secondary => AnalysisChoice.Export,
            _ => choice,
        };
    }

    /// <param name="lists">Playlists to save; the one being edited when null. Several are saved as one file each in a folder.</param>
    public async Task SaveM3uAsync(IReadOnlyList<ExportPlaylist>? lists = null)
    {
        if (lists is null || lists.Count == 1)
        {
            var one = lists?[0];
            // .m3u8 is UTF-8, so names with accents survive.
            if (await SavePickerHelper.PickAsync(one is null ? vm.SafeName : PlaylistStore.SafeName(one.Name), "M3U playlist", ".m3u8", ".m3u") is { } path)
                await WriteAsync(path, one is null ? vm.ToM3u() : PlaylistWriter.ToM3u(one.Tracks));
            return;
        }
        if (await FolderPickerHelper.PickAsync() is not { } folder) return;
        foreach (var l in lists)
            await WriteAsync(Path.Combine(folder, PlaylistStore.SafeName(l.Name) + ".m3u8"), PlaylistWriter.ToM3u(l.Tracks));
        vm.ReportStatus($"Saved {lists.Count:N0} M3U files to {folder}");
    }

    /// <param name="lists">Playlists to save; the one being edited when null. Several go into one file.</param>
    public async Task SaveRekordboxXmlAsync(IReadOnlyList<ExportPlaylist>? lists = null)
    {
        var name = lists is null ? vm.SafeName : lists.Count == 1 ? PlaylistStore.SafeName(lists[0].Name) : "Tagr playlists";
        if (await SavePickerHelper.PickAsync(name, "Rekordbox XML", ".xml") is { } path)
            await WriteAsync(path, lists is null ? vm.ToRekordboxXml() : PlaylistWriter.ToRekordboxXml(lists.Select(l => (l.Name, l.Tracks)).ToList()));
    }

    public async Task PlayFileAsync(string path)
    {
        var known = App.Library.AllTracks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var items = await Task.Run(() => PlaylistReader.ReadM3u(path)
            .Where(File.Exists)
            .Select(p => known.TryGetValue(p, out var t) ? PlayerItem.From(t) : new PlayerItem(p, Path.GetFileNameWithoutExtension(p), ""))
            .ToList());
        if (items.Count == 0)
        {
            await ConfirmAsync("Nothing to play", "None of the songs were found.", null);
            return;
        }
        App.Player.Play(items, isPlaylist: true);
    }

    public async Task<bool> ConfirmAsync(string title, string text, string? confirm)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirm ?? "",
            CloseButtonText = confirm is null ? "OK" : "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = root(),
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task OpenFileAsync(bool addToCurrent)
    {
        if (await PickFileAsync() is { } path) await vm.OpenAsync(path, Path.GetFileNameWithoutExtension(path), addToCurrent);
    }

    private static async Task<string?> PickFileAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add(".m3u8");
        picker.FileTypeFilter.Add(".m3u");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async Task WriteAsync(string path, string text)
    {
        try
        {
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
            vm.ReportSaved(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ConfirmAsync("Couldn't save", ex.Message, null);
        }
    }


    private string Megabytes() => (vm.TotalBytes / (1024.0 * 1024.0)).ToString("N0");

    private static MenuFlyoutItem Item(string text, string glyph, RoutedEventHandler click, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        item.Click += click;
        return item;
    }
}
