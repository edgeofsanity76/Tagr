using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Tagr.App.ViewModels;

/// <summary>Makes the square JPEG covers that players show (Windows' own imaging, no extra libraries).</summary>
public static class ArtworkResizer
{
    /// <summary>The image scaled and centre-cropped to <paramref name="size"/>×<paramref name="size"/>, as JPEG.</summary>
    public static byte[]? Resize(byte[] image, int size) => ResizeAsync(image, size).GetAwaiter().GetResult();

    private static async Task<byte[]?> ResizeAsync(byte[] image, int size)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(image.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        if (w == 0 || h == 0) return null;
        var scale = (double)size / Math.Min(w, h);
        uint sw = Math.Max((uint)size, (uint)Math.Round(w * scale)), sh = Math.Max((uint)size, (uint)Math.Round(h * scale));
        var transform = new BitmapTransform
        {
            ScaledWidth = sw,
            ScaledHeight = sh,
            Bounds = new BitmapBounds { X = (sw - (uint)size) / 2, Y = (sh - (uint)size) / 2, Width = (uint)size, Height = (uint)size },
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
            [new KeyValuePair<string, BitmapTypedValue>("ImageQuality", new BitmapTypedValue(0.9f, Windows.Foundation.PropertyType.Single))]);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)size, (uint)size, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
