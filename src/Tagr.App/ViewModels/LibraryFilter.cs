using System.Globalization;
using Tagr.Core.Playlists;

namespace Tagr.App.ViewModels;

/// <summary>An active filter shown as a removable chip above the library list.</summary>
public sealed class FilterChip(string label, Action remove)
{
    public string Label { get; } = label;
    public void Remove() => remove();
}

/// <summary>
/// The library's advanced filters. Every rule that is set must match (AND). Saved in settings so the last filters are
/// remembered.
/// </summary>
public sealed class LibraryFilter : ObservableObject
{
    public static IReadOnlyList<string> TextFields { get; } =
        ["Any tag", "Title", "Artist", "Album", "Album artist", "Genre", "Composer", "Comment", "File name", "Folder"];

    public static IReadOnlyList<string> TextOps { get; } = ["contains", "is", "is empty", "is not empty"];

    private int _textField, _textOp;
    private string _text = "", _genres = "";
    private double _fromYear = double.NaN, _toYear = double.NaN, _minBpm = double.NaN, _maxBpm = double.NaN;
    private double _minStars = double.NaN;
    private double _minMinutes = double.NaN, _maxMinutes = double.NaN, _minBitrate = double.NaN;
    private DateTimeOffset? _addedAfter;
    private bool _incomplete, _estimated, _notAnalysed;
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private bool _loading;

    public event EventHandler? Changed;

    public IReadOnlyList<string> TextFieldNames => TextFields;
    public IReadOnlyList<string> TextOpNames => TextOps;

    public int TextField { get => _textField; set => Set(ref _textField, Math.Max(0, value)); }
    public int TextOp { get => _textOp; set { if (Set(ref _textOp, Math.Max(0, value))) OnPropertyChanged(nameof(TextNeedsValue)); } }
    public bool TextNeedsValue => _textOp < 2;
    public string Text { get => _text; set => Set(ref _text, value ?? ""); }
    public string Genres { get => _genres; set => Set(ref _genres, value ?? ""); }
    public double FromYear { get => _fromYear; set => Set(ref _fromYear, value); }
    public double ToYear { get => _toYear; set => Set(ref _toYear, value); }
    public double MinBpm { get => _minBpm; set => Set(ref _minBpm, value); }
    public double MaxBpm { get => _maxBpm; set => Set(ref _maxBpm, value); }
    public double MinMinutes { get => _minMinutes; set => Set(ref _minMinutes, value); }
    public double MaxMinutes { get => _maxMinutes; set => Set(ref _maxMinutes, value); }
    public double MinBitrate { get => _minBitrate; set => Set(ref _minBitrate, value); }
    public double MinStars { get => _minStars; set => Set(ref _minStars, value); }
    public DateTimeOffset? AddedAfter { get => _addedAfter; set => Set(ref _addedAfter, value); }
    public bool Incomplete { get => _incomplete; set => Set(ref _incomplete, value); }
    public bool Estimated { get => _estimated; set => Set(ref _estimated, value); }
    public bool NotAnalysed { get => _notAnalysed; set => Set(ref _notAnalysed, value); }

    public IReadOnlyList<string> KeyCodes => HarmonicOrder.AllCodes;
    public bool IsKeySelected(string code) => _keys.Contains(code);
    public void SetKey(string code, bool on) { if (on ? _keys.Add(code) : _keys.Remove(code)) Raise(); }
    public string KeysText => _keys.Count == 0 ? "Any key" : string.Join(", ", HarmonicOrder.AllCodes.Where(_keys.Contains));

    /// <summary>The active rules, each with a way to remove it.</summary>
    public IReadOnlyList<FilterChip> Chips
    {
        get
        {
            var chips = new List<FilterChip>();
            if (_textOp >= 2 || _text.Trim().Length > 0)
                chips.Add(new($"{TextFields[_textField]} {TextOps[_textOp]}{(TextNeedsValue ? $" \"{_text.Trim()}\"" : "")}",
                    () => { _textOp = 0; _text = ""; Raise(nameof(Text), nameof(TextOp), nameof(TextNeedsValue)); }));
            if (Range(_fromYear, _toYear, "") is { } years) chips.Add(new($"Year {years}", () => { _fromYear = _toYear = double.NaN; Raise(nameof(FromYear), nameof(ToYear)); }));
            if (Range(_minBpm, _maxBpm, "") is { } bpm) chips.Add(new($"BPM {bpm}", () => { _minBpm = _maxBpm = double.NaN; Raise(nameof(MinBpm), nameof(MaxBpm)); }));
            if (_keys.Count > 0) chips.Add(new($"Key {KeysText}", () => { _keys.Clear(); Raise(); }));
            if (Split(_genres).Count > 0) chips.Add(new($"Genre {_genres.Trim()}", () => { _genres = ""; Raise(nameof(Genres)); }));
            if (Range(_minMinutes, _maxMinutes, " min") is { } time) chips.Add(new($"Time {time}", () => { _minMinutes = _maxMinutes = double.NaN; Raise(nameof(MinMinutes), nameof(MaxMinutes)); }));
            if (!double.IsNaN(_minBitrate)) chips.Add(new($"Bitrate ≥ {_minBitrate:0} kbps", () => { _minBitrate = double.NaN; Raise(nameof(MinBitrate)); }));
            if (!double.IsNaN(_minStars)) chips.Add(new($"Rating ≥ {_minStars:0}★", () => { _minStars = double.NaN; Raise(nameof(MinStars)); }));
            if (_addedAfter is { } d) chips.Add(new($"Added since {d:yyyy-MM-dd}", () => { _addedAfter = null; Raise(nameof(AddedAfter)); }));
            if (_incomplete) chips.Add(new("Missing tags", () => { _incomplete = false; Raise(nameof(Incomplete)); }));
            if (_estimated) chips.Add(new("Estimated BPM", () => { _estimated = false; Raise(nameof(Estimated)); }));
            if (_notAnalysed) chips.Add(new("Not analyzed", () => { _notAnalysed = false; Raise(nameof(NotAnalysed)); }));
            return chips;
        }
    }

    public bool HasChips => Chips.Count > 0;
    public string Header => Chips.Count is var n && n == 0 ? "Filters" : $"Filters ({n})";

    public void Clear()
    {
        _loading = true;
        TextField = TextOp = 0;
        Text = Genres = "";
        FromYear = ToYear = MinBpm = MaxBpm = MinMinutes = MaxMinutes = MinBitrate = MinStars = double.NaN;
        AddedAfter = null;
        Incomplete = Estimated = NotAnalysed = false;
        _keys.Clear();
        _loading = false;
        Raise();
    }

    public bool Matches(TrackRow r)
    {
        if (_textOp >= 2 || _text.Trim().Length > 0)
        {
            var values = _textField == 0
                ? new[] { r.Title, r.Artist, r.Album, r.AlbumArtist, r.Genre, r.Composer, r.Comment, r.FileName }
                : [Field(r, _textField)];
            var v = _text.Trim();
            bool Blank(string s) => string.IsNullOrWhiteSpace(s) || s == "—";
            var ok = _textOp switch
            {
                0 => values.Any(s => s.Contains(v, StringComparison.CurrentCultureIgnoreCase)),
                1 => values.Any(s => string.Equals(s.Trim(), v, StringComparison.CurrentCultureIgnoreCase)),
                2 => values.All(Blank),
                _ => values.Any(s => !Blank(s)),
            };
            if (!ok) return false;
        }
        var year = r.File.Current.Year;
        if (!double.IsNaN(_fromYear) && (year is null || year < _fromYear)) return false;
        if (!double.IsNaN(_toYear) && (year is null || year > _toYear)) return false;
        var bpm = r.Analysis?.Bpm;
        if (!double.IsNaN(_minBpm) && (bpm is null || bpm < _minBpm)) return false;
        if (!double.IsNaN(_maxBpm) && (bpm is null || bpm > _maxBpm)) return false;
        if (_keys.Count > 0 && (r.Analysis?.Camelot is not { } c || !_keys.Contains(c))) return false;
        var genres = Split(_genres);
        if (genres.Count > 0 && !genres.Any(g => r.Genre.Contains(g, StringComparison.CurrentCultureIgnoreCase))) return false;
        var minutes = r.File.Duration?.TotalMinutes;
        if (!double.IsNaN(_minMinutes) && (minutes is null || minutes < _minMinutes)) return false;
        if (!double.IsNaN(_maxMinutes) && (minutes is null || minutes > _maxMinutes)) return false;
        if (!double.IsNaN(_minBitrate) && (r.File.Extra?.Bitrate ?? 0) < _minBitrate) return false;
        if (!double.IsNaN(_minStars) && (r.Rating ?? 0) < _minStars) return false;
        if (_addedAfter is { } after && (r.File.Extra?.Added ?? DateTime.MinValue) < after.Date) return false;
        if (_incomplete && !r.HasIssues) return false;
        if (_estimated && !r.IsBpmEstimated) return false;
        if (_notAnalysed && r.Analysis is not null) return false;
        return true;
    }

    /// <summary>The filters as text, for settings.</summary>
    public Dictionary<string, string> Save()
    {
        var c = CultureInfo.InvariantCulture;
        var d = new Dictionary<string, string>
        {
            ["field"] = _textField.ToString(c), ["op"] = _textOp.ToString(c), ["text"] = _text, ["genres"] = _genres,
            ["keys"] = string.Join(",", _keys), ["incomplete"] = _incomplete.ToString(), ["estimated"] = _estimated.ToString(),
            ["notAnalysed"] = _notAnalysed.ToString(),
        };
        void Num(string k, double v) { if (!double.IsNaN(v)) d[k] = v.ToString(c); }
        Num("fromYear", _fromYear); Num("toYear", _toYear); Num("minBpm", _minBpm); Num("maxBpm", _maxBpm);
        Num("minStars", _minStars);
        Num("minMinutes", _minMinutes); Num("maxMinutes", _maxMinutes); Num("minBitrate", _minBitrate);
        if (_addedAfter is { } a) d["addedAfter"] = a.ToString("o", c);
        return d;
    }

    public void Load(IReadOnlyDictionary<string, string>? d)
    {
        if (d is null || d.Count == 0) return;
        var c = CultureInfo.InvariantCulture;
        double Num(string k) => d.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, c, out var n) ? n : double.NaN;
        int Int(string k) => d.TryGetValue(k, out var v) && int.TryParse(v, c, out var n) ? n : 0;
        bool Bool(string k) => d.TryGetValue(k, out var v) && bool.TryParse(v, out var b) && b;
        _loading = true;
        TextField = Math.Min(Int("field"), TextFields.Count - 1);
        TextOp = Math.Min(Int("op"), TextOps.Count - 1);
        Text = d.GetValueOrDefault("text") ?? "";
        Genres = d.GetValueOrDefault("genres") ?? "";
        FromYear = Num("fromYear"); ToYear = Num("toYear"); MinBpm = Num("minBpm"); MaxBpm = Num("maxBpm");
        MinStars = Num("minStars"); MinMinutes = Num("minMinutes"); MaxMinutes = Num("maxMinutes"); MinBitrate = Num("minBitrate");
        AddedAfter = d.TryGetValue("addedAfter", out var a) && DateTimeOffset.TryParse(a, c, DateTimeStyles.None, out var t) ? t : null;
        Incomplete = Bool("incomplete"); Estimated = Bool("estimated"); NotAnalysed = Bool("notAnalysed");
        _keys.Clear();
        foreach (var k in (d.GetValueOrDefault("keys") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) _keys.Add(k);
        _loading = false;
        Raise();
    }

    private static string Field(TrackRow r, int field) => field switch
    {
        1 => r.Title, 2 => r.Artist, 3 => r.Album, 4 => r.AlbumArtist, 5 => r.Genre, 6 => r.Composer, 7 => r.Comment,
        8 => r.FileName, _ => r.Folder,
    };

    private static string? Range(double from, double to, string unit) =>
        double.IsNaN(from) && double.IsNaN(to) ? null
        : double.IsNaN(to) ? $"≥ {from:0.##}{unit}"
        : double.IsNaN(from) ? $"≤ {to:0.##}{unit}"
        : $"{from:0.##}–{to:0.##}{unit}";

    private static IReadOnlyList<string> Split(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        if (!_loading) Raise();
        return true;
    }

    private void Raise(params string[] names)
    {
        foreach (var n in names) OnPropertyChanged(n);
        OnPropertyChanged(nameof(Chips));
        OnPropertyChanged(nameof(HasChips));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(KeysText));
        if (!_loading) Changed?.Invoke(this, EventArgs.Empty);
    }
}
