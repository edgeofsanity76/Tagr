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
        // SEARCH (20) is always added at the end: without it players grey out their search button.
        Assert.Equal(new[] { ((byte)17, (byte)1), ((byte)5, (byte)2), ((byte)11, (byte)3), ((byte)20, (byte)4) }, shown);
        Assert.Equal(PdbRows.RekordboxMenu.Length, rows.Count);

        var sorts = RekordboxUsbExport.SortRows(layout).Where(r => r[4] != 1).Select(r => (r[0], r[5])).ToList();
        Assert.Equal(new[] { ((byte)25, (byte)1), ((byte)5, (byte)2) }, sorts);
    }

    [Fact]
    public void Search_is_not_added_twice_when_chosen()
    {
        var layout = new PlayerLayout(["SEARCH", "ARTIST"], ["DEFAULT"]);
        Assert.Equal(new[] { "SEARCH", "ARTIST" }, layout.ExportedCategories);
        var shown = RekordboxUsbExport.MenuRows(layout).Where(r => r[5] == 0).Select(r => r[0]).ToList();
        Assert.Equal(new byte[] { 20, 2 }, shown);
    }

    [Fact]
    public void Adding_to_a_stick_shows_search_if_it_was_hidden()
    {
        var old = RekordboxUsbExport.MenuRows(new PlayerLayout(["ARTIST", "YEAR"], ["DEFAULT"])).ToList();
        // the old menu as an earlier export wrote it: SEARCH hidden
        var oldSearch = old.Single(r => r[0] == 20);
        oldSearch[5] = 1; oldSearch[6] = 0;
        var fixedRows = RekordboxUsbExport.WithSearch(old).ToList();
        var shown = fixedRows.Where(r => r[5] == 0).OrderBy(r => r[6]).Select(r => r[0]).ToList();
        Assert.Equal(new byte[] { 2, 7, 20 }, shown);
        Assert.Equal(old.Count, fixedRows.Count);
    }
}
