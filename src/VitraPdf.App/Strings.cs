using Microsoft.Windows.ApplicationModel.Resources;

namespace VitraPdf.App;

/// <summary>Text used from code. Text in XAML is matched by x:Uid.</summary>
internal static class Strings
{
    private static readonly ResourceLoader Loader = new();

    public static string Get(string name) => Loader.GetString(name);
}
