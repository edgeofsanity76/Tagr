using Tagr.Core.Rekordbox;

namespace Tagr.Core.Tests;

public class PlayerLayoutTests
{
    [Fact]
    public void Default_layout_writes_exactly_what_rekordbox_wrote()
    {
        var menu = RekordboxUsbExport.MenuRows(PlayerLayout.Default).Select(Convert.ToHexString).ToList();
        var expected = PdbRows.RekordboxMenu.Select(r => Convert.ToHexString(PdbRows.Menu(r.Category, r.Content, r.Kind, r.Visibility, r.Sort))).ToList();
        Assert.Equal(expected, menu);

        var sorts = RekordboxUsbExport.SortRows(PlayerLayout.Default).Select(Convert.ToHexString).ToList();
        Assert.Equal(PdbRows.RekordboxTable18.Select(Convert.ToHexString).ToList(), sorts);
    }

    [Fact]
    public void Chosen_categories_are_shown_in_order_and_the_rest_hidden()
    {
        var layout = new PlayerLayout(["PLAYLIST", "BPM", "KEY"], ["DEFAULT", "BPM"]);
        var rows = RekordboxUsbExport.MenuRows(layout).ToList();

        var shown = rows.Where(r => r[5] == 0).Select(r => (Id: r[0], Sort: r[6])).ToList();
        Assert.Equal(new[] { ((byte)17, (byte)1), ((byte)5, (byte)2), ((byte)11, (byte)3) }, shown);
        Assert.Equal(PdbRows.RekordboxMenu.Length, rows.Count);

        var sorts = RekordboxUsbExport.SortRows(layout).Where(r => r[4] != 1).Select(r => (r[0], r[5])).ToList();
        Assert.Equal(new[] { ((byte)25, (byte)1), ((byte)5, (byte)2) }, sorts);
    }
}
