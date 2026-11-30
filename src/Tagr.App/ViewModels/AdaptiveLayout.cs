using Microsoft.UI.Xaml;

namespace Tagr.App.ViewModels;

/// <summary>
/// The app's layout mode, from the width the pages actually get (which already accounts for display scaling:
/// a 1280 px window at 150% gives about 850 px). Track lists bind their less important columns to this, so a narrow
/// window drops Year, Genre, Status and similar columns instead of squeezing every column unreadable.
/// </summary>
public sealed class AdaptiveLayout : ObservableObject
{
    /// <summary>Below this content width, lists drop their extra columns.</summary>
    public const double NarrowBelow = 1000;

    public static AdaptiveLayout Current { get; } = new();

    private bool _isNarrow;

    public bool IsNarrow
    {
        get => _isNarrow;
        private set
        {
            if (!SetProperty(ref _isNarrow, value)) return;
            foreach (var name in new[] { nameof(WideOnly), nameof(Px48), nameof(Px130), nameof(Px52), nameof(Px60), nameof(Px64), nameof(Px120), nameof(Star1_2), nameof(Star1_5), nameof(Star2), nameof(PlayerInfoWidth), nameof(OptionsPanelWidth), nameof(ListSpacing) })
                OnPropertyChanged(name);
        }
    }

    public void Update(double contentWidth) => IsNarrow = contentWidth > 0 && contentWidth < NarrowBelow;

    /// <summary>Collapsed in a narrow window.</summary>
    public Visibility WideOnly => _isNarrow ? Visibility.Collapsed : Visibility.Visible;

    // Column widths that become 0 in a narrow window.
    public GridLength Px48 => Wide(new GridLength(48));
    public GridLength Px130 => Wide(new GridLength(130));
    public GridLength Px52 => Wide(new GridLength(52));
    public GridLength Px60 => Wide(new GridLength(60));
    public GridLength Px64 => Wide(new GridLength(64));
    public GridLength Px120 => Wide(new GridLength(120));
    public GridLength Star1_2 => Wide(new GridLength(1.2, GridUnitType.Star));
    public GridLength Star1_5 => Wide(new GridLength(1.5, GridUnitType.Star));
    public GridLength Star2 => Wide(new GridLength(2, GridUnitType.Star));

    /// <summary>Gap between list columns: smaller when narrow (hidden columns still take a gap each).</summary>

    public double ListSpacing => _isNarrow ? 4 : 12;

    

    /// <summary>Width of the options panel on the Playlists page.</summary>
    public GridLength OptionsPanelWidth => new(_isNarrow ? 270 : 320);

    /// <summary>Space for the song title in the player bar.</summary>
    public GridLength PlayerInfoWidth => new(_isNarrow ? 160 : 260);

    private GridLength Wide(GridLength width) => _isNarrow ? new GridLength(0) : width;
}
