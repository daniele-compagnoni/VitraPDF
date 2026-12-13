using System.Runtime.InteropServices.WindowsRuntime;
using VitraPdf.Core;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace VitraPdf.App.Reader;

/// <summary>Turning a picture into a page.</summary>
public sealed partial class ReaderView
{
    private const long MostPixels = 100_000_000;

    private static async Task PictureToPdfAsync(string picture, string page)
    {
        var file = await StorageFile.GetFileFromPathAsync(picture);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if ((long)decoder.PixelWidth * decoder.PixelHeight > MostPixels) throw new InvalidDataException("The picture is too large.");

        // A JPEG that is already the right way up goes in as it is.
        if (decoder.DecoderInformation.CodecId == BitmapDecoder.JpegDecoderId && await IsUprightAsync(decoder)
            && PagePdf.Jpeg(page, await File.ReadAllBytesAsync(picture), decoder.DpiX))
            return;

        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = data.DetachPixelData();
        int width = (int)decoder.OrientedPixelWidth, height = (int)decoder.OrientedPixelHeight;
        var rgb = new byte[width * height * 3];
        for (int from = 0, to = 0; to < rgb.Length; from += 4)
        {
            // Over white paper: premultiplied colour plus what shows through.
            int through = 255 - pixels[from + 3];
            rgb[to++] = (byte)Math.Min(pixels[from + 2] + through, 255);
            rgb[to++] = (byte)Math.Min(pixels[from + 1] + through, 255);
            rgb[to++] = (byte)Math.Min(pixels[from] + through, 255);
        }
        await Task.Run(() => PagePdf.Pixels(page, width, height, rgb, decoder.DpiX));
    }

    private static async Task<bool> IsUprightAsync(BitmapDecoder decoder)
    {
        const string orientation = "System.Photo.Orientation";
        try
        {
            var found = await decoder.BitmapProperties.GetPropertiesAsync([orientation]);
            return !found.TryGetValue(orientation, out var value) || value.Value is not ushort turned || turned == 1;
        }
        catch (Exception)
        {
            return false; // no way to tell, so let the decoder deal with it
        }
    }
}
