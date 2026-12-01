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

    public async Task ExportFolderAsync()
    {
        var target = await FolderPickerHelper.PickAsync();
        if (target is null) return;
        var folder = Path.Combine(target, PlaylistStore.SafeName(vm.PlaylistName));
        if (await ConfirmAsync("Copy to folder", $"{vm.Rows.Count:N0} songs, {Megabytes()} MB\n{folder}", "Copy"))
            await vm.ExportToFolderAsync(target);
    }

    public async Task ExportUsbAsync()
    {
        var drive = await FolderPickerHelper.PickAsync();
        if (drive is null) return;
        var existing = File.Exists(Path.Combine(drive, "PIONEER", "rekordbox", "export.pdb"));
        var (needed, free) = await Task.Run(() => SpaceNeeded(drive));
        if (free is { } f && needed > f && !await ConfirmAsync("Not enough space",
                $"This export needs about {Tagr.Core.Rekordbox.UsbSize.Format(needed)} more on {drive}, which has {Tagr.Core.Rekordbox.UsbSize.Format(f)} free. " +
                "It will stop when the drive is full. Remove some songs, or use a bigger drive.", "Export anyway"))
            return;
        var text = $"{vm.Rows.Count:N0} songs, {Megabytes()} MB\n{drive}" +
                   (existing ? "\n\nThe Rekordbox library on this drive will be replaced." : "");
        if (!await ConfirmAsync("Export to Rekordbox USB", text, existing ? "Replace" : "Export")) return;

        // Songs without a proper analysis get no waveform or a shaky beatgrid on the player: ask first.
        var paths = vm.Rows.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var check = await Task.Run(() => paths.Select(p => (Path: p, Analysis: App.Analysis.TryGet(p))).ToList());
        var failed = paths.Where(p => App.AnalysisService.GetState(p).Phase == AnalysisPhase.Failed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = check.Where(c => c.Analysis is null && !failed.Contains(c.Path)).Select(c => c.Path).ToList();
        var estimated = check.Where(c => c.Analysis is { Tempo: null or { IsConfident: false } }).Select(c => c.Path).ToList();
        var problems = missing.Concat(estimated).Concat(failed).ToList();
        HashSet<string>? skip = null;
        if (problems.Count > 0)
        {
            switch (await AskAboutAnalysisAsync(missing.Count, estimated.Count, failed.Count, problems))
            {
                case AnalysisChoice.Analyse:
                    App.AnalysisService.AnalyseMissing(missing, estimated);
                    while (App.AnalysisService.IsRunning) await Task.Delay(500);
                    break;
                case AnalysisChoice.Skip:
                    skip = problems.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;
                case AnalysisChoice.Cancel:
                    return;
            }
        }
        await vm.ExportToUsbAsync(drive, skip);
    }

    private enum AnalysisChoice { Analyse, Export, Skip, Cancel }

    private async Task<AnalysisChoice> AskAboutAnalysisAsync(int missing, int estimated, int failed, IReadOnlyList<string> problems)
    {
        var parts = new List<string>();
        if (missing > 0) parts.Add($"{missing:N0} not analyzed");
        if (estimated > 0) parts.Add($"{estimated:N0} estimated BPM");
        if (failed > 0) parts.Add($"{failed:N0} failed");
        var names = vm.Rows.Where(r => problems.Contains(r.Path, StringComparer.OrdinalIgnoreCase))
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

    public async Task SaveM3uAsync()
    {
        // .m3u8 is UTF-8, so names with accents survive.
        if (await SavePickerHelper.PickAsync(vm.SafeName, "M3U playlist", ".m3u8", ".m3u") is { } path)
            await WriteAsync(path, vm.ToM3u());
    }

    public async Task SaveRekordboxXmlAsync()
    {
        if (await SavePickerHelper.PickAsync(vm.SafeName, "Rekordbox XML", ".xml") is { } path)
            await WriteAsync(path, vm.ToRekordboxXml());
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

    /// <summary>
    /// Room the export still needs on the drive (songs already there from an earlier export aren't copied again) and
    /// the drive's free space, or null when it can't be read.
    /// </summary>
    private (long Needed, long? Free) SpaceNeeded(string drive)
    {
        long needed = 0;
        foreach (var p in Tagr.Core.Rekordbox.RekordboxUsbExport.Plan(vm.Rows.Select(r => r.Track.Track).ToList()))
        {
            var target = Path.Combine(drive, p.DrivePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            var there = Tagr.Core.Rekordbox.UsbSize.FileBytes(target);
            needed += Tagr.Core.Rekordbox.UsbSize.TrackBytes(p.Track) - (there == p.FileSize ? there : 0);
        }
        try { return (needed, new DriveInfo(Path.GetPathRoot(drive)!).AvailableFreeSpace); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return (needed, null); }
    }

    private string Megabytes() => (vm.TotalBytes / (1024.0 * 1024.0)).ToString("N0");

    private static MenuFlyoutItem Item(string text, string glyph, RoutedEventHandler click, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        item.Click += click;
        return item;
    }
}
