using System.Collections.ObjectModel;
using Tagr.Core.Rekordbox;

namespace Tagr.App.ViewModels;

/// <summary>One choice in the player settings: a category or sort option, ticked to show it.</summary>
public sealed class PlayerOption(string name, bool isOn, bool required = false) : ObservableObject
{
    private bool _isOn = isOn || required;
    public string Name { get; } = name;

    /// <summary>Always exported (SEARCH: without it the player's search button is greyed out), so it can't be unticked.</summary>
    public bool IsRequired { get; } = required;
    public bool CanChange => !IsRequired;
    public string? Tip => IsRequired ? "Always included: without it the player's search button is greyed out" : null;
    public string Label { get; } = name switch
    {
        "BPM" => "BPM",
        "DJ PLAY COUNT" => "DJ play count",
        _ => name[..1] + name[1..].ToLowerInvariant(),
    };
    public bool IsOn { get => _isOn; set { if (SetProperty(ref _isOn, value)) Changed?.Invoke(this, EventArgs.Empty); } }
    public event EventHandler? Changed;
}

/// <summary>
/// Which browse categories and sort options a player shows for a Tagr USB export, and in what order (drag to reorder).
/// Saved in settings and applied on every export.
/// </summary>
public sealed class PlayerLayoutSettings
{
    public ObservableCollection<PlayerOption> Categories { get; }
    public ObservableCollection<PlayerOption> Sorts { get; }

    public PlayerLayoutSettings()
    {
        var current = Current();
        Categories = Build(current.Categories, PlayerLayout.AllCategories);
        Sorts = Build(current.Sorts, PlayerLayout.AllSorts);
    }

    /// <summary>The saved layout (rekordbox's defaults if nothing has been chosen).</summary>
    public static PlayerLayout Current() => new(
        App.Settings.PlayerCategories is { Count: > 0 } c ? c : PlayerLayout.Default.Categories,
        App.Settings.PlayerSorts is { Count: > 0 } s ? s : PlayerLayout.Default.Sorts);

    public void Reset()
    {
        App.Settings.PlayerCategories = [];
        App.Settings.PlayerSorts = [];
        App.SaveSettings();
        Refill(Categories, PlayerLayout.Default.Categories, PlayerLayout.AllCategories);
        Refill(Sorts, PlayerLayout.Default.Sorts, PlayerLayout.AllSorts);
    }

    private bool _refilling;

    private ObservableCollection<PlayerOption> Build(IReadOnlyList<string> shown, IReadOnlyList<string> all)
    {
        var list = new ObservableCollection<PlayerOption>();
        Refill(list, shown, all);
        list.CollectionChanged += (_, _) => Save();
        return list;
    }

    // Shown options first, in their order, then the rest.
    private void Refill(ObservableCollection<PlayerOption> list, IReadOnlyList<string> shown, IReadOnlyList<string> all)
    {
        _refilling = true;
        list.Clear();
        foreach (var name in shown.Where(all.Contains).Concat(all.Where(n => !shown.Contains(n))))
        {
            var option = new PlayerOption(name, shown.Contains(name), ReferenceEquals(all, PlayerLayout.AllCategories) && PlayerLayout.Required.Contains(name));
            option.Changed += (_, _) => Save();
            list.Add(option);
        }
        _refilling = false;
    }

    private void Save()
    {
        if (_refilling || Categories is null || Sorts is null) return;
        App.Settings.PlayerCategories = Categories.Where(o => o.IsOn).Select(o => o.Name).ToList();
        App.Settings.PlayerSorts = Sorts.Where(o => o.IsOn).Select(o => o.Name).ToList();
        App.SaveSettings();
    }
}
