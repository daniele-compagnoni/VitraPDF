using System.Globalization;
using System.Xml.Linq;
using Xunit;

namespace VitraPdf.Core.Tests;

/// <summary>The design asks for 4.5:1 contrast for text. This checks the colour tokens themselves.</summary>
public class ContrastTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("Light")]
    [InlineData("Default")] // the dark dictionary
    public void Text_colours_are_readable_on_desk_and_panels(string theme)
    {
        var colours = Colours(theme);
        var failures = new List<string>();
        foreach (var text in new[] { "TextPrimaryColor", "TextSecondaryColor", "InkColor", "UnsavedColor", "SuccessColor", "DangerColor" })
            foreach (var surface in new[] { "DeskColor", "PanelColor" })
            {
                var ratio = Ratio(colours[text], colours[surface]);
                if (ratio < 4.5) failures.Add($"{text} on {surface}: {ratio:F2}:1");
            }

        Assert.True(failures.Count == 0, string.Join(", ", failures));
    }

    private static Dictionary<string, string> Colours(string theme)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "VitraPDF.slnx"))) folder = folder.Parent!;

        var document = XDocument.Load(Path.Combine(folder.FullName, "src", "VitraPdf.App", "Theme", "PaperAndInk.xaml"));
        return document.Descendants()
            .Single(e => e.Name.LocalName == "ResourceDictionary" && (string?)e.Attribute(Xaml + "Key") == theme)
            .Elements().Where(e => e.Name.LocalName == "Color")
            .ToDictionary(e => (string)e.Attribute(Xaml + "Key")!, e => e.Value.Trim());
    }

    private static double Ratio(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var c = int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }
}
