using Windows.Storage.Pickers;

namespace Tagr.App;

internal static class SavePickerHelper
{
    /// <summary>Asks where to save a file. Returns the chosen path, or null if cancelled.</summary>
    public static async Task<string?> PickAsync(string suggestedName, string description, params string[] extensions)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
            SuggestedFileName = suggestedName,
        };
        picker.FileTypeChoices.Add(description, extensions.ToList());

        // Unpackaged WinUI apps must tell the picker which window owns it.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }
}
