using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VitraPdf.App;

/// <summary>
/// Offers VitraPDF for .pdf files, for the current user only. It never makes itself the default:
/// only the user can, in Windows Settings. The MSIX package takes this over in Phase 11.
/// </summary>
internal static partial class FileRegistration
{
    private const string ProgId = "VitraPDF.Document";
    private const string Classes = @"Software\Classes";
    private const string Capabilities = @"Software\VitraPDF\Capabilities";

    public static bool IsRegistered
    {
        get
        {
            using var command = Registry.CurrentUser.OpenSubKey($@"{Classes}\{ProgId}\shell\open\command");
            return command?.GetValue(null) is string value && value == Command(Environment.ProcessPath!);
        }
    }

    public static void Add(string program, string typeName)
    {
        Set($@"{Classes}\{ProgId}", null, typeName);
        Set($@"{Classes}\{ProgId}\DefaultIcon", null, $"\"{program}\",0");
        Set($@"{Classes}\{ProgId}\shell\open\command", null, Command(program));
        Set($@"{Classes}\.pdf\OpenWithProgids", ProgId, "");
        Set(Capabilities, "ApplicationName", "VitraPDF");
        Set(Capabilities, "ApplicationDescription", "VitraPDF");
        Set($@"{Capabilities}\FileAssociations", ".pdf", ProgId);
        Set(@"Software\RegisteredApplications", "VitraPDF", Capabilities);
        NotifyShell();
    }

    public static void Remove()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\{ProgId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\VitraPDF", throwOnMissingSubKey: false);
        using (var openWith = Registry.CurrentUser.OpenSubKey($@"{Classes}\.pdf\OpenWithProgids", writable: true))
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue("VitraPDF", throwOnMissingValue: false);
        NotifyShell();
    }

    private static string Command(string program) => $"\"{program}\" \"%1\"";

    private static void Set(string key, string? name, string value)
    {
        using var opened = Registry.CurrentUser.CreateSubKey(key);
        opened.SetValue(name, value);
    }

    private static void NotifyShell() => SHChangeNotify(0x08000000 /* associations changed */, 0, 0, 0);

    [LibraryImport("shell32")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
