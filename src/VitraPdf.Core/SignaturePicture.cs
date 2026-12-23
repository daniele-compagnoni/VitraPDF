using System.Buffers.Binary;
using System.IO.Compression;

namespace VitraPdf.Core;

/// <summary>The look of a visual signature: colour and transparency, each compressed as a PDF holds them.</summary>
/// <param name="Colour">RGB samples, deflated.</param>
/// <param name="Alpha">One byte of opacity per pixel, deflated.</param>
public sealed record SignaturePicture(int Width, int Height, byte[] Colour, byte[] Alpha)
{
    /// <summary>Takes BGRA pixels with premultiplied alpha, as Windows renders them, and trims the empty border.</summary>
    /// <returns>Null when nothing in the picture can be seen.</returns>
    public static SignaturePicture? FromBgra(int width, int height, ReadOnlySpan<byte> pixels)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (pixels[(y * width + x) * 4 + 3] < 8) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        if (right < 0) return null;

        int w = right - left + 1, h = bottom - top + 1;
        var colour = new byte[w * h * 3];
        var alpha = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int from = ((top + y) * width + left + x) * 4, to = y * w + x;
                int a = pixels[from + 3];
                alpha[to] = (byte)a;
                if (a == 0) continue;
                for (int c = 0; c < 3; c++) colour[to * 3 + c] = (byte)Math.Min(pixels[from + 2 - c] * 255 / a, 255);
            }
        return new SignaturePicture(w, h, Deflate(colour), Deflate(alpha));
    }

    /// <summary>A picture from samples as a PDF image holds them.</summary>
    /// <param name="colour">RGB, a byte each, not compressed.</param>
    /// <param name="alpha">One byte of opacity per pixel, not compressed; null for opaque.</param>
    /// <returns>Null when the samples are not the size the sides say.</returns>
    public static SignaturePicture? FromSamples(int width, int height, byte[] colour, byte[]? alpha)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192) return null;
        long pixels = (long)width * height;
        if (colour.Length != pixels * 3 || (alpha is not null && alpha.Length != pixels)) return null;
        return new SignaturePicture(width, height, Deflate(colour), Deflate(alpha ?? Enumerable.Repeat((byte)255, (int)pixels).ToArray()));
    }

    /// <summary>Back to premultiplied BGRA, to show on screen.</summary>
    public byte[] ToBgra()
    {
        byte[] colour = Inflate(Colour, Width * Height * 3), alpha = Inflate(Alpha, Width * Height);
        var pixels = new byte[Width * Height * 4];
        for (int i = 0; i < alpha.Length; i++)
        {
            for (int c = 0; c < 3; c++) pixels[i * 4 + 2 - c] = (byte)(colour[i * 3 + c] * alpha[i] / 255);
            pixels[i * 4 + 3] = alpha[i];
        }
        return pixels;
    }

    public byte[] ToBytes()
    {
        var bytes = new byte[12 + Colour.Length + Alpha.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, Width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), Height);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), Colour.Length);
        Colour.CopyTo(bytes, 12);
        Alpha.CopyTo(bytes, 12 + Colour.Length);
        return bytes;
    }

    /// <returns>Null when the bytes are not a picture stored by <see cref="ToBytes"/>.</returns>
    public static SignaturePicture? FromBytes(byte[] bytes)
    {
        if (bytes.Length < 12) return null;
        int width = BinaryPrimitives.ReadInt32LittleEndian(bytes), height = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
        int colour = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || colour < 0 || colour > bytes.Length - 12) return null;
        return new SignaturePicture(width, height, bytes[12..(12 + colour)], bytes[(12 + colour)..]);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(data);
        return packed.ToArray();
    }

    private static byte[] Inflate(byte[] data, int length)
    {
        var plain = new byte[length];
        using var zip = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        zip.ReadExactly(plain);
        return plain;
    }
}
