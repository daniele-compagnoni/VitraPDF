using System.Runtime.InteropServices;
using VitraPdf.Core;

namespace VitraPdf.RenderHost;

/// <summary>The printers Windows knows about.</summary>
public static unsafe partial class Printers
{
    private const uint Local = 2, Connected = 4;
    private const int ModeOut = 2, ModePrompt = 4, ModeIn = 8, Accepted = 1;

    public static IReadOnlyList<string> All()
    {
        uint needed, count;
        EnumPrintersW(Local | Connected, null, 4, null, 0, &needed, &count);
        if (needed == 0) return [];
        var buffer = new byte[needed];
        fixed (byte* start = buffer)
        {
            if (!EnumPrintersW(Local | Connected, null, 4, start, needed, &needed, &count)) return [];
            var names = new string[count];
            for (int i = 0; i < count; i++) names[i] = Marshal.PtrToStringUni(((PrinterInfo*)start)[i].Name) ?? "";
            return names.Where(n => n.Length > 0).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public static string? Default()
    {
        uint length = 0;
        GetDefaultPrinterW(null, &length);
        if (length == 0) return null;
        var name = new char[length];
        fixed (char* start = name) return GetDefaultPrinterW(start, &length) ? new string(start) : null;
    }

    /// <summary>Shows the printer driver's own settings window.</summary>
    /// <param name="settings">The settings chosen before, or null for the printer's defaults.</param>
    /// <returns>The new settings (Windows' DEVMODE), or null when cancelled or unavailable.</returns>
    public static byte[]? EditSettings(nint window, string printer, byte[]? settings)
    {
        if (!OpenPrinterW(printer, out var handle, 0)) return null;
        try
        {
            int size = DocumentPropertiesW(0, handle, printer, null, null, 0);
            if (size <= 0) return null;
            var result = new byte[size];
            fixed (byte* output = result)
            fixed (byte* input = settings)
            {
                int mode = ModeOut | ModePrompt | (input is null ? 0 : ModeIn);
                return DocumentPropertiesW(window, handle, printer, output, input, mode) == Accepted ? result : null;
            }
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    /// <returns>The paper the printer would use, or null when the printer cannot be asked.</returns>
    public static Sheet? Paper(string printer, byte[]? settings)
    {
        nint context;
        fixed (byte* mode = settings) context = CreateICW(null, printer, null, mode);
        if (context == 0) return null;
        try
        {
            return SheetOf(context);
        }
        finally
        {
            DeleteDC(context);
        }
    }

    internal static Sheet SheetOf(nint context) => new(
        GetDeviceCaps(context, 110), GetDeviceCaps(context, 111),
        GetDeviceCaps(context, 112), GetDeviceCaps(context, 113),
        GetDeviceCaps(context, 8), GetDeviceCaps(context, 10),
        GetDeviceCaps(context, 88), GetDeviceCaps(context, 90));

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo
    {
        public nint Name, Server;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DocInfo
    {
        public int Size;
        public nint Name, Output, DataType;
        public uint Type;
    }

    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumPrintersW(uint flags, string? name, uint level, byte* buffer, uint size, uint* needed, uint* count);

    [LibraryImport("winspool.drv")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDefaultPrinterW(char* name, uint* length);

    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinterW(string name, out nint printer, nint defaults);

    [LibraryImport("winspool.drv")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClosePrinter(nint printer);

    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DocumentPropertiesW(nint window, nint printer, string device, byte* output, byte* input, int mode);

    [LibraryImport("gdi32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateICW(string? driver, string device, string? port, byte* mode);

    [LibraryImport("gdi32", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint CreateDCW(string? driver, string device, string? port, byte* mode);

    [LibraryImport("gdi32")]
    private static partial int GetDeviceCaps(nint context, int index);

    [LibraryImport("gdi32")]
    internal static partial int StartDocW(nint context, DocInfo* info);

    [LibraryImport("gdi32")] internal static partial int StartPage(nint context);
    [LibraryImport("gdi32")] internal static partial int EndPage(nint context);
    [LibraryImport("gdi32")] internal static partial int EndDoc(nint context);
    [LibraryImport("gdi32")] internal static partial int AbortDoc(nint context);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteDC(nint context);
}
