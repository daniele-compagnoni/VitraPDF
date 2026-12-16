using System.Runtime.InteropServices.WindowsRuntime;
using VitraPdf.Core;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace VitraPdf.App;

/// <summary>Saves pictures again as smaller JPEGs, with the codecs Windows has. Used in the edit worker.</summary>
internal sealed class PictureShrinker : IPictureShrinker
{
    public ShrunkPicture? Shrink(PictureData picture, int longestSide, int quality)
    {
        try
        {
            // The worker's main thread must not wait on these itself.
            return Task.Run(() => ShrinkAsync(picture, longestSide, quality)).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return null; // a picture Windows cannot read stays as it is
        }
    }

    private static async Task<ShrunkPicture?> ShrinkAsync(PictureData picture, int longestSide, int quality)
    {
        double scale = Math.Min(1.0, longestSide / (double)Math.Max(picture.Width, picture.Height));
        int width = Math.Max((int)Math.Round(picture.Width * scale), 1), height = Math.Max((int)Math.Round(picture.Height * scale), 1);
        bool grey = picture.Channels == 1;
        var format = grey ? BitmapPixelFormat.Gray8 : BitmapPixelFormat.Bgra8;

        byte[] pixels;
        using var source = new InMemoryRandomAccessStream();
        if (picture.IsJpeg)
        {
            await source.WriteAsync(picture.Data.AsBuffer());
            source.Seek(0);
        }
        else
        {
            var writer = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, source);
            writer.SetPixelData(format, BitmapAlphaMode.Ignore, (uint)picture.Width, (uint)picture.Height, 96, 96,
                grey ? picture.Data : Bgra(picture.Data));
            await writer.FlushAsync();
            source.Seek(0);
        }

        var decoder = await BitmapDecoder.CreateAsync(source);
        if (decoder.PixelWidth != picture.Width || decoder.PixelHeight != picture.Height) return null;
        var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height, InterpolationMode = BitmapInterpolationMode.Fant };
        // A PDF takes no notice of a JPEG's orientation or colour tags, so neither does this.
        var data = await decoder.GetPixelDataAsync(format, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        pixels = data.DetachPixelData();

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(quality / 100f, PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(format, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();

        var jpeg = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(jpeg.AsBuffer(), (uint)jpeg.Length, InputStreamOptions.None);
        return Channels(jpeg) is int channels and (1 or 3) ? new ShrunkPicture(jpeg, width, height, channels) : null;
    }

    private static byte[] Bgra(byte[] rgb)
    {
        var bgra = new byte[rgb.Length / 3 * 4];
        for (int from = 0, to = 0; from < rgb.Length; from += 3)
        {
            bgra[to++] = rgb[from + 2];
            bgra[to++] = rgb[from + 1];
            bgra[to++] = rgb[from];
            bgra[to++] = 255;
        }
        return bgra;
    }

    /// <summary>How many colour channels the JPEG actually has, which the PDF must agree with.</summary>
    private static int Channels(byte[] jpeg)
    {
        for (int at = 2; at + 9 < jpeg.Length && jpeg[at] == 0xFF; at += 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]))
            if (jpeg[at + 1] is 0xC0 or 0xC1 or 0xC2) return jpeg[at + 9];
        return 0;
    }
}
