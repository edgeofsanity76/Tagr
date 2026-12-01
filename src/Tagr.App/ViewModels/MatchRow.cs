using Microsoft.UI.Dispatching;
using Tagr.Core.Matching;
using Tagr.Core.Models;
using Tagr.Core.Tagging;

namespace Tagr.App.ViewModels;

public enum ReviewSection
{
    NeedsDecision,
    Ready,
    NoMatch,
    UpToDate,
}

/// <summary>Columns the Match &amp; update list can be grouped by.</summary>
public enum MatchGroupBy
{
    None,
    Status,
    Artist,
    Album,
    Year,
    Genre,
    Folder,
}

/// <summary>
/// One track on the Match &amp; update page: its current tags, the chosen match, anything typed in by hand and what would change.
/// </summary>
public sealed class MatchRow : AnalysedRow
{
    private const string Dash = "—";
    private readonly TagEdits _edits = new();
    private int _selectedIndex;
    private bool? _isAccepted;
    private WriteMode _mode;

    public MatchRow(MatchResult result, WriteMode mode)
    {
        Result = result;
        _mode = mode;
        _selectedIndex = result.SuggestedIndex;
        CandidateLabels = result.Candidates.Select(Label).ToList();
        Section = result.Status switch
        {
            MatchStatus.NeedsDecision => ReviewSection.NeedsDecision,
            MatchStatus.NoMatch => ReviewSection.NoMatch,
            _ => HasChanges ? ReviewSection.Ready : ReviewSection.UpToDate,
        };

        // Confident matches (including the earliest of several releases) are ticked for you. Strong matches whose
        // releases differ are ticked but stay under Needs your decision; weak matches wait for you to tick them.
        Analysis = App.AnalysisService.Get(result.Track.Path);
        State = App.AnalysisService.GetState(result.Track.Path);
        Rating = App.Ratings.Get(result.Track.Path) ?? result.Track.Current.Rating;

        // Tagr's own pick is ticked; Apply writes it if it changes anything (including a BPM analysed later).
        _isAccepted = result.Status == MatchStatus.Confident;
    }

    public MatchResult Result { get; }
    public TrackFile Track => Result.Track;
    public ReviewSection Section { get; }
    public IReadOnlyList<string> CandidateLabels { get; }
    public bool HasCandidates => CandidateLabels.Count > 0;
    public bool HasEdits => _edits.Count > 0;

    /// <summary>The tick box works once there is something to apply: a match, or values typed in.</summary>
    public bool CanAccept => HasCandidates || HasEdits;

    public string Reason => Result.Reason;
    public string FileName => Track.FileName;
    public string Folder => System.IO.Path.GetDirectoryName(Track.Path) ?? "";

    /// <summary>
    /// What the columns show: the tags the file will have after Apply when the row is ticked, otherwise the tags it has now.
    /// </summary>
    public TagData Shown => IsAccepted == true && Proposed is { } p ? p : Track.Current;

    // Editable columns. Typing in one ticks the row; the value wins over both the file and the match.
    public string TitleValue { get => TagEdits.Get(Shown, TagField.Title); set => Edit(TagField.Title, value); }
    public string ArtistValue { get => TagEdits.Get(Shown, TagField.Artist); set => Edit(TagField.Artist, value); }
    public string AlbumValue { get => TagEdits.Get(Shown, TagField.Album); set => Edit(TagField.Album, value); }
    public string YearValue { get => TagEdits.Get(Shown, TagField.Year); set => Edit(TagField.Year, value); }
    public string GenreValue { get => TagEdits.Get(Shown, TagField.Genre); set => Edit(TagField.Genre, value); }

    // Shown dimmed in empty cells: the chosen match's value, else what the file name suggests, else a dash.
    public string TitlePlaceholder => Hint(MatchedTags?.Title, Track.ParsedName.Title);
    public string ArtistPlaceholder => Hint(MatchedTags?.Artist, Track.ParsedName.Artist);
    public string AlbumPlaceholder => Hint(MatchedTags?.Album);
    public string YearPlaceholder => Hint(MatchedTags?.Year?.ToString());
    public string GenrePlaceholder => Hint(MatchedTags?.Genre);

    private static string Hint(params string?[] options) => options.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o)) ?? Dash;

    public bool IsLookedUp => Result.Reason != ReviewViewModel.NotLookedUp;

    public string StatusText => !IsLookedUp ? "Not looked up" : Section switch
    {
        ReviewSection.NeedsDecision => "Check",
        ReviewSection.Ready => "Ready",
        ReviewSection.NoMatch => "No changes",
        _ => "Up to date",
    };

    public Microsoft.UI.Xaml.Media.Brush StatusBrush => (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources[!IsLookedUp ? "SystemFillColorNeutralBrush" : Section switch
    {
        ReviewSection.NeedsDecision => "SystemFillColorCautionBrush",
        ReviewSection.Ready => "AccentFillColorDefaultBrush",
        ReviewSection.NoMatch => "SystemFillColorCriticalBrush",
        _ => "SystemFillColorSuccessBrush",
    }];

    /// <summary>The heading this row falls under when the list is grouped (uses the values shown in the columns).</summary>
    public string GroupKey(MatchGroupBy by) => by switch
    {
        MatchGroupBy.Status => StatusText,
        MatchGroupBy.Artist => Missing(Shown.Artist ?? Track.ParsedName.Artist, "Unknown artist"),
        MatchGroupBy.Album => Missing(Shown.Album, "No album"),
        MatchGroupBy.Year => Missing(TagEdits.Get(Shown, TagField.Year), "No year"),
        MatchGroupBy.Genre => Missing(Shown.Genre, "No genre"),
        MatchGroupBy.Folder => Folder,
        _ => "",
    };

    /// <summary>The value a filter looks at for <paramref name="field"/> (the value shown in the column).</summary>
    public string FilterValue(TagField field) => TagEdits.Get(Shown, field);

    private static string Missing(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (!SetProperty(ref _selectedIndex, value)) return;
            if (value >= 0) IsAccepted = true; // choosing a match means you want it
            RaiseProposalChanged();
        }
    }

    public bool? IsAccepted
    {
        get => _isAccepted;
        set
        {
            if (!SetProperty(ref _isAccepted, value)) return;
            RaiseShownChanged(); // ticking or unticking switches the columns between new and current tags
            AcceptedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? AcceptedChanged;

    public ScoredCandidate? Selected =>
        _selectedIndex >= 0 && _selectedIndex < Result.Candidates.Count ? Result.Candidates[_selectedIndex] : null;

    /// <summary>What the chosen match would write, before anything typed in by hand.</summary>
    private TagData? MatchedTags => Selected is { } s ? TagMerger.Merge(Track.Current, s.Tags, _mode) : null;

    /// <summary>The tags that Apply would write: the chosen match (if any) with typed-in values on top.</summary>
    public TagData? Proposed => WithBpm(MatchedTags is { } m ? _edits.ApplyTo(m) : HasEdits ? _edits.ApplyTo(Track.Current) : null);

    // The detected tempo goes in the BPM tag too (whole beats, as ID3 stores it).
    private TagData? WithBpm(TagData? tags)
    {
        if (tags is null) return null;
        if (Analysis?.Bpm is { } bpm) tags = tags with { Bpm = (uint)Math.Round(bpm) };
        if (App.Ratings.Get(Track.Path) is { } stars) tags = tags with { Rating = stars };
        return tags;
    }

    protected override void OnAnalysisChanged() => RaiseProposalChanged();

    /// <summary>A match was picked (the match box and changes line are left blank otherwise).</summary>
    public bool HasProposal => Proposed is not null;

    public bool HasChanges => Proposed is { } p && !TagWriter.Same(Track.Current, p);

    public bool WillApply => IsAccepted == true && HasChanges;

    public string ScoreText => Selected is { } s ? $"{s.Score:P0} match" : "";

    /// <summary>One short line under the match, for example "3 changes: Album, Year, Genre · edited".</summary>
    public string ChangesSummary
    {
        get
        {
            if (Proposed is null) return "";
            var changed = Changes().Select(c => c.Name).ToList();
            var text = changed.Count switch
            {
                0 => "",
                1 => $"1 change: {changed[0]}",
                _ => $"{changed.Count} changes: {string.Join(", ", changed)}",
            };
            return HasEdits ? text + " · edited" : text;
        }
    }

    /// <summary>Every change in full, one per line, for the tooltip. For example "Year: — → 1995".</summary>
    public string ChangesText
    {
        get
        {
            if (Proposed is null) return IsLookedUp ? Reason : "";
            var lines = Changes().Select(c => $"{c.Name}: {c.Before ?? Dash} → {c.After ?? Dash}").ToList();
            return lines.Count == 0 ? "The file already has these tags." : string.Join("\n", lines);
        }
    }

    private IEnumerable<(string Name, string? Before, string? After)> Changes()
    {
        if (Proposed is not { } p) yield break;
        var c = Track.Current;
        foreach (var change in new (string, string?, string?)[]
                 {
                     ("Title", c.Title, p.Title),
                     ("Artist", c.Artist, p.Artist),
                     ("Album artist", c.AlbumArtist, p.AlbumArtist),
                     ("Album", c.Album, p.Album),
                     ("Year", c.Year?.ToString(), p.Year?.ToString()),
                     ("Genre", c.Genre, p.Genre),
                     ("Track", c.TrackNumber?.ToString(), p.TrackNumber?.ToString()),
                 })
        {
            var before = Clean(change.Item2);
            var after = Clean(change.Item3);
            if (before != after) yield return (change.Item1, before, after);
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public void SetMode(WriteMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        RaiseProposalChanged();
    }

    private void Edit(TagField field, string? text)
    {
        if (TagEdits.Get(Shown, field) == (text ?? "").Trim()) return; // nothing actually changed

        if (!_edits.Set(field, text, MatchedTags ?? Track.Current))
        {
            // Not a valid value (for example letters in Year): put the old value back once the edit has finished.
            DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() => OnPropertyChanged(FieldProperty(field)));
            return;
        }

        if (HasChanges) IsAccepted = true; // typing a value means you want it written
        RaiseProposalChanged();
    }

    private static string FieldProperty(TagField field) => field switch
    {
        TagField.Title => nameof(TitleValue),
        TagField.Artist => nameof(ArtistValue),
        TagField.Album => nameof(AlbumValue),
        TagField.Year => nameof(YearValue),
        _ => nameof(GenreValue),
    };

    private void RaiseShownChanged()
    {
        OnPropertyChanged(nameof(TitleValue));
        OnPropertyChanged(nameof(ArtistValue));
        OnPropertyChanged(nameof(AlbumValue));
        OnPropertyChanged(nameof(YearValue));
        OnPropertyChanged(nameof(GenreValue));
    }

    private void RaiseProposalChanged()
    {
        OnPropertyChanged(nameof(ChangesText));
        OnPropertyChanged(nameof(ChangesSummary));
        OnPropertyChanged(nameof(TitlePlaceholder));
        OnPropertyChanged(nameof(ArtistPlaceholder));
        OnPropertyChanged(nameof(AlbumPlaceholder));
        OnPropertyChanged(nameof(YearPlaceholder));
        OnPropertyChanged(nameof(GenrePlaceholder));
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasProposal));
        OnPropertyChanged(nameof(HasEdits));
        OnPropertyChanged(nameof(CanAccept));
        RaiseShownChanged();
        AcceptedChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string Label(ScoredCandidate c)
    {
        var t = c.Tags;
        var details = string.Join(", ", new[] { t.Album, t.Year?.ToString(), t.Genre }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return $"{t.Artist ?? "?"} – {t.Title ?? "?"}" + (details.Length > 0 ? $"  ({details})" : "") + $"  · {c.Score:P0}";
    }
}
