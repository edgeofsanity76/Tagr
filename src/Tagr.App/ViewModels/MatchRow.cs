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

/// <summary>One track on the Match &amp; update page: its current tags, the chosen match and what would change.</summary>
public sealed class MatchRow : ObservableObject
{
    private const string Dash = "—";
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
            MatchStatus.NoMatch when result.Candidates.Count == 0 => ReviewSection.NoMatch,
            MatchStatus.NoMatch => ReviewSection.NoMatch,
            _ => HasChanges ? ReviewSection.Ready : ReviewSection.UpToDate,
        };

        // Confident matches are ticked for you; anything uncertain waits for your decision.
        _isAccepted = Section == ReviewSection.Ready;
    }

    public MatchResult Result { get; }
    public TrackFile Track => Result.Track;
    public ReviewSection Section { get; }
    public IReadOnlyList<string> CandidateLabels { get; }
    public bool HasCandidates => CandidateLabels.Count > 0;

    public string Title => Track.Current.Title ?? Track.ParsedName.Title;
    public string Subtitle => $"{Track.Current.Artist ?? Track.ParsedName.Artist ?? "Unknown artist"} · {Track.FileName}";
    public string Reason => Result.Reason;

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
            if (SetProperty(ref _isAccepted, value))
                AcceptedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? AcceptedChanged;

    public ScoredCandidate? Selected =>
        _selectedIndex >= 0 && _selectedIndex < Result.Candidates.Count ? Result.Candidates[_selectedIndex] : null;

    public TagData? Proposed => Selected is { } s ? TagMerger.Merge(Track.Current, s.Tags, _mode) : null;

    public bool HasChanges => Proposed is { } p && !TagWriter.Same(Track.Current, p);

    public bool WillApply => IsAccepted == true && HasChanges;

    public string ScoreText => Selected is { } s ? $"{s.Score:P0} match" : "";

    /// <summary>For example "Year: — → 1995   Genre: — → Britpop".</summary>
    public string ChangesText
    {
        get
        {
            if (Proposed is not { } p) return Section == ReviewSection.NoMatch ? Reason : "Choose a match";
            var c = Track.Current;
            var parts = new List<string>();
            Add(parts, "Title", c.Title, p.Title);
            Add(parts, "Artist", c.Artist, p.Artist);
            Add(parts, "Album artist", c.AlbumArtist, p.AlbumArtist);
            Add(parts, "Album", c.Album, p.Album);
            Add(parts, "Year", c.Year?.ToString(), p.Year?.ToString());
            Add(parts, "Genre", c.Genre, p.Genre);
            Add(parts, "Track", c.TrackNumber?.ToString(), p.TrackNumber?.ToString());
            return parts.Count == 0 ? "Already up to date" : string.Join("     ", parts);
        }
    }

    public void SetMode(WriteMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        RaiseProposalChanged();
    }

    private void RaiseProposalChanged()
    {
        OnPropertyChanged(nameof(ChangesText));
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(HasChanges));
        AcceptedChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void Add(List<string> parts, string name, string? before, string? after)
    {
        var b = string.IsNullOrWhiteSpace(before) ? null : before.Trim();
        var a = string.IsNullOrWhiteSpace(after) ? null : after.Trim();
        if (b != a) parts.Add($"{name}: {b ?? Dash} → {a ?? Dash}");
    }

    private static string Label(ScoredCandidate c)
    {
        var t = c.Tags;
        var details = string.Join(", ", new[] { t.Album, t.Year?.ToString(), t.Genre }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return $"{t.Artist ?? "?"} – {t.Title ?? "?"}" + (details.Length > 0 ? $"  ({details})" : "") + $"  · {c.Score:P0}";
    }
}
