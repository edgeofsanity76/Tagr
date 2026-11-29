using Windows.Storage.Pickers;

namespace Tagr.App;

internal static class FolderPickerHelper
{
    public static async Task<string?> PickAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add("*");

        // Unpackaged WinUI apps must tell the picker which window owns it.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
