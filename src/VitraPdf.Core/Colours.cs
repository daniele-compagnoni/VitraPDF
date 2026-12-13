namespace VitraPdf.Core;

public enum PageColours
{
    Original,
    Sepia,
    Night,
}

/// <summary>Recolours rendered BGRA pixels. The document itself is not changed.</summary>
public static class Recolour
{
    // Night runs from a warm near-black paper to a soft off-white ink, to avoid glare.
    private const int NightPaper = 30, NightInk = 220;

    public static void Apply(Span<byte> pixels, PageColours colours)
    {
        if (colours == PageColours.Sepia)
        {
            // Multiply by a cream paper colour (#F4ECD8).
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(pixels[i] * 0xD8 / 255);
                pixels[i + 1] = (byte)(pixels[i + 1] * 0xEC / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * 0xF4 / 255);
            }
        }
        else if (colours == PageColours.Night)
        {
            // Turn lightness upside down and keep the hue, so a red heading stays red.
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int shift = 255 - Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                pixels[i] = (byte)(NightPaper + (b + shift) * (NightInk - NightPaper) / 255);
                pixels[i + 1] = (byte)(NightPaper + (g + shift) * (NightInk - NightPaper) / 255);
                pixels[i + 2] = (byte)(NightPaper + (r + shift) * (NightInk - NightPaper) / 255);
            }
        }
    }
}
