using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tagr.Core.Models;
using Tagr.Core.Playlists;

namespace Tagr.App.Views;

/// <summary>
/// Makes a new playlist from the songs of other playlists that pass a filter: years (the song's original year, not a
/// compilation's reissue date), genre, BPM, stars and artist. Shows how many songs match as the filter changes.
/// </summary>
internal static class PlaylistFromDialog
{
    public sealed record Result(string Name, IReadOnlyList<TrackFile> Tracks, string Description);

    public static async Task<Result?> AskAsync(XamlRoot root, IReadOnlyList<(string Name, IReadOnlyList<TrackFile> Tracks)> sources)
    {
        // Each song once, in the order of the playlists.
        var songs = sources.SelectMany(s => s.Tracks).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var thisYear = DateTime.Now.Year;
        var years = songs.ToDictionary(t => t.Path, t => PlaylistBuilder.OriginalYear(t, App.Settings.LibraryFolders, thisYear), StringComparer.OrdinalIgnoreCase);
        var from = sources.Count == 1 ? sources[0].Name : $"{sources.Count} playlists";

        var name = new TextBox { Header = "New playlist name", Text = $"{from} (filtered)" };
        var fromYear = Number("From year", 1900, thisYear);
        var toYear = Number("To year", 1900, thisYear);
        // Genres: the genre tags these songs have, most common first, ticked in a drop-down (none ticked = any genre).
        static IEnumerable<string> GenresOf(TrackFile t) =>
            (t.Current.Genre ?? "").Split([';', ',', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var genreCounts = songs.SelectMany(GenresOf).GroupBy(g => g, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Name: g.First(), Count: g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Name).ToList();
        var chosenGenres = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var genreButton = new DropDownButton { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Content = "Any genre" };
        var genreList = new StackPanel { Spacing = 0 };
        var genreFlyout = new Flyout { Content = new ScrollViewer { Content = genreList, MaxHeight = 360, MinWidth = 240 } };
        genreButton.Flyout = genreFlyout;
        var genre = new StackPanel { Spacing = 4 };
        genre.Children.Add(new TextBlock { Text = "Genre" });
        genre.Children.Add(genreButton);
        if (genreCounts.Count == 0) genreButton.IsEnabled = false;
        var artist = new TextBox { Header = "Artist contains", PlaceholderText = "Any artist" };
        var minBpm = Number("Min BPM", 40, 250);
        var maxBpm = Number("Max BPM", 40, 250);
        var rating = new ComboBox { Header = "Rating", HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0 };
        foreach (var label in new[] { "Any rating", "★ and up", "★★ and up", "★★★ and up", "★★★★ and up", "★★★★★ only" }) rating.Items.Add(label);
        rating.SelectedIndex = 0;
        var count = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 4, 0, 0) };
        var note = new TextBlock { Opacity = 0.65, TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Text = "Years are when a song first came out (a remaster on a 2019 reissue of a 1984 album counts as 1984). BPM needs the song to be analyzed." };

        static NumberBox Number(string header, double min, double max) => new()
        {
            Header = header, Minimum = min, Maximum = max, Value = double.NaN, PlaceholderText = "Any",
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, SmallChange = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        static bool Has(NumberBox b) => !double.IsNaN(b.Value);

        List<TrackFile> Matches() => songs.Where(t =>
        {
            var year = years[t.Path];
            if (Has(fromYear) && (year is null || year < fromYear.Value)) return false;
            if (Has(toYear) && (year is null || year > toYear.Value)) return false;
            if (chosenGenres.Count > 0 && !GenresOf(t).Any(chosenGenres.Contains)) return false;
            if (artist.Text.Trim() is { Length: > 0 } a && !(t.Current.Artist ?? t.ParsedName.Artist ?? "").Contains(a, StringComparison.CurrentCultureIgnoreCase)) return false;
            if (Has(minBpm) || Has(maxBpm))
            {
                if (App.AnalysisService.Get(t.Path)?.Bpm is not { } bpm) return false;
                if (Has(minBpm) && bpm < minBpm.Value) return false;
                if (Has(maxBpm) && bpm > maxBpm.Value) return false;
            }
            if (rating.SelectedIndex > 0 && ((t.Current.Rating ?? App.Ratings.Get(t.Path)) ?? 0) < rating.SelectedIndex) return false;
            return true;
        }).ToList();

        // A name that says what the filter is, until the user types their own.
        var nameTouched = false;
        var settingName = false;
        name.TextChanged += (_, _) => { if (!settingName) nameTouched = true; };
        void Update()
        {
            var n = Matches().Count;
            count.Text = $"{n:N0} of {songs.Count:N0} songs match";
            if (nameTouched) return;
            var parts = new List<string>();
            if (Has(fromYear) || Has(toYear)) parts.Add(Has(fromYear) && Has(toYear) ? $"{fromYear.Value:0}–{toYear.Value:0}" : Has(fromYear) ? $"{fromYear.Value:0} on" : $"to {toYear.Value:0}");
            if (chosenGenres.Count > 0) parts.Add(string.Join(", ", chosenGenres.Take(3)) + (chosenGenres.Count > 3 ? "…" : ""));
            if (artist.Text.Trim().Length > 0) parts.Add(artist.Text.Trim());
            if (Has(minBpm) || Has(maxBpm)) parts.Add($"{(Has(minBpm) ? minBpm.Value.ToString("0") : "")}–{(Has(maxBpm) ? maxBpm.Value.ToString("0") : "")} BPM");
            if (rating.SelectedIndex > 0) parts.Add($"{rating.SelectedIndex}★+");
            settingName = true;
            name.Text = parts.Count == 0 ? $"{from} (filtered)" : $"{from} · {string.Join(" · ", parts)}";
            settingName = false;
        }
        foreach (var box in new[] { fromYear, toYear, minBpm, maxBpm }) box.ValueChanged += (_, _) => Update();
        rating.SelectionChanged += (_, _) => Update();
        foreach (var (g, n) in genreCounts)
        {
            var box = new CheckBox { Content = $"{g} ({n:N0})", Tag = g };
            box.Checked += (_, _) => { chosenGenres.Add(g); GenresChanged(); };
            box.Unchecked += (_, _) => { chosenGenres.Remove(g); GenresChanged(); };
            genreList.Children.Add(box);
        }
        void GenresChanged()
        {
            genreButton.Content = chosenGenres.Count == 0 ? "Any genre" : string.Join(", ", chosenGenres);
            Update();
        }
        artist.TextChanged += (_, _) => Update();
        Update();

        Grid Pair(FrameworkElement a, FrameworkElement b)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(b, 1);
            g.Children.Add(a);
            g.Children.Add(b);
            return g;
        }
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(new TextBlock { Text = $"From {from}: {songs.Count:N0} songs", Opacity = 0.75 });
        panel.Children.Add(Pair(fromYear, toYear));
        panel.Children.Add(Pair(genre, artist));
        panel.Children.Add(Pair(minBpm, maxBpm));
        panel.Children.Add(Pair(rating, new Border()));
        panel.Children.Add(name);
        panel.Children.Add(count);
        panel.Children.Add(note);

        var dialog = new ContentDialog
        {
            Title = "New playlist from playlists",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Create playlist",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (Matches().Count == 0 || string.IsNullOrWhiteSpace(name.Text)) e.Cancel = true; // nothing to make
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var description = $"Made from {string.Join(", ", sources.Select(s => s.Name))}";
        return new Result(name.Text.Trim(), Matches(), description);
    }
}
