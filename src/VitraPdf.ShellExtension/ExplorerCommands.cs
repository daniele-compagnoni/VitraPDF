using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace VitraPdf.ShellExtension;

// The entries VitraPDF adds to Explorer's right-click menu on PDF files. They do nothing
// themselves: each starts the app with the selected files and says what to do with them.

[GeneratedComInterface]
[Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9")]
internal partial interface IExplorerCommand
{
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetTitle(nint items);
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetIcon(nint items);
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetToolTip(nint items);
    Guid GetCanonicalName();
    uint GetState(nint items, int okToBeSlow);
    void Invoke(IShellItemArray? items, nint context);
    uint GetFlags();
    nint EnumSubCommands();
}

[GeneratedComInterface]
[Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
internal partial interface IShellItemArray
{
    nint BindToHandler(nint context, in Guid handler, in Guid iid);
    nint GetPropertyStore(int flags, in Guid iid);
    nint GetPropertyDescriptionList(nint key, in Guid iid);
    uint GetAttributes(int how, uint mask);
    uint GetCount();
    IShellItem GetItemAt(uint index);
    nint EnumItems();
}

[GeneratedComInterface]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IShellItem
{
    nint BindToHandler(nint context, in Guid handler, in Guid iid);
    IShellItem GetParent();
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetDisplayName(uint kind);
    uint GetAttributes(uint mask);
    int Compare(IShellItem other, uint hint);
}

[GeneratedComInterface]
[Guid("00000001-0000-0000-c000-000000000046")]
internal partial interface IClassFactory
{
    [PreserveSig]
    int CreateInstance(nint outer, in Guid iid, out nint instance);
    void LockServer(int fLock);
}

[GeneratedComClass]
internal sealed partial class Command(string title, string? verb) : IExplorerCommand
{
    private const uint FileSystemPath = 0x80058000;

    public string GetTitle(nint items) => title;

    public string GetIcon(nint items) => $"{App},0";

    public string GetToolTip(nint items) => title;

    public Guid GetCanonicalName() => Guid.Empty;

    public uint GetState(nint items, int okToBeSlow) => 0; // enabled

    public uint GetFlags() => 0;

    public nint EnumSubCommands() => throw new NotImplementedException();

    public void Invoke(IShellItemArray? items, nint context)
    {
        if (items is null) return;
        var start = new ProcessStartInfo(App) { UseShellExecute = false };
        if (verb is not null) start.ArgumentList.Add(verb);
        uint count = items.GetCount();
        int length = 0;
        for (uint i = 0; i < count; i++)
        {
            string path;
            try
            {
                path = items.GetItemAt(i).GetDisplayName(FileSystemPath);
            }
            catch (COMException)
            {
                continue; // something with no place on disk
            }
            length += path.Length + 3;
            if (length > 30_000) break; // as much as one command line holds
            start.ArgumentList.Add(path);
        }
        if (start.ArgumentList.Count == (verb is null ? 0 : 1)) return;
        Process.Start(start)?.Dispose();
    }

    private static string App => Path.Combine(Path.GetDirectoryName(Module.Path)!, "VitraPDF.exe");
}

[GeneratedComClass]
internal sealed partial class Factory(Func<Command> make) : IClassFactory
{
    public int CreateInstance(nint outer, in Guid iid, out nint instance)
    {
        instance = 0;
        if (outer != 0) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
        var unknown = Module.Wrappers.GetOrCreateComInterfaceForObject(make(), CreateComInterfaceFlags.None);
        try
        {
            return Marshal.QueryInterface(unknown, in iid, out instance);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    public void LockServer(int fLock) { }
}

internal static unsafe partial class Module
{
    // The same ids are in the package manifest.
    private static readonly Guid Open = new("6e0e5c51-9a0b-4b53-9c59-3f0d2a7b1a01");
    private static readonly Guid Desk = new("6e0e5c51-9a0b-4b53-9c59-3f0d2a7b1a02");
    private static readonly Guid Merge = new("6e0e5c51-9a0b-4b53-9c59-3f0d2a7b1a03");

    public static StrategyBasedComWrappers Wrappers { get; } = new();

    public static string Path { get; } = Find();

    [UnmanagedCallersOnly(EntryPoint = "DllGetClassObject")]
    public static int GetClassObject(Guid* id, Guid* iid, nint* result)
    {
        *result = 0;
        Func<Command>? make =
            *id == Open ? () => new Command("Open in VitraPDF", null) :
            *id == Desk ? () => new Command("Add to VitraPDF Desk", "--desk") :
            *id == Merge ? () => new Command("Merge with VitraPDF", "--merge") : null;
        if (make is null) return unchecked((int)0x80040111); // CLASS_E_CLASSNOTAVAILABLE
        var unknown = Wrappers.GetOrCreateComInterfaceForObject(new Factory(make), CreateComInterfaceFlags.None);
        try
        {
            return Marshal.QueryInterface(unknown, in *iid, out *result);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "DllCanUnloadNow")]
    public static int CanUnloadNow() => 1; // S_FALSE: a native .NET library cannot be unloaded

    /// <summary>Where this DLL is. The process it runs in is Windows' own, so that says nothing.</summary>
    private static string Find()
    {
        delegate* unmanaged<int> here = &CanUnloadNow;
        if (!GetModuleHandleEx(6 /* from an address, without holding on */, (nint)here, out nint module)) throw new InvalidOperationException();
        char* name = stackalloc char[1024];
        uint length = GetModuleFileName(module, name, 1024);
        return new string(name, 0, (int)length);
    }

    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleExW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetModuleHandleEx(uint flags, nint address, out nint module);

    [LibraryImport("kernel32", EntryPoint = "GetModuleFileNameW")]
    private static partial uint GetModuleFileName(nint module, char* name, uint size);
}
