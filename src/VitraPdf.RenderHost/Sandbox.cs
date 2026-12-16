using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VitraPdf.RenderHost;

/// <summary>
/// Takes rights away from a worker process before it reads a file nobody vouches for. A flaw in a
/// PDF engine then meets a process that cannot change the user's files or settings, start programs
/// or make new code. It can still read files: that is how it opens documents.
/// </summary>
public static unsafe partial class Sandbox
{
    /// <summary>Restricts this process, for good. Each step stands alone: one that Windows refuses does not stop the others.</summary>
    /// <returns>False when the integrity level, which the rest leans on, could not be lowered.</returns>
    public static bool Enter()
    {
        RemovePrivileges();
        bool lowered = LowerIntegrity();
        Mitigate(13, 1); // ProcessChildProcessPolicy: no child processes
        Mitigate(6, 1); // ProcessExtensionPointDisablePolicy: no hooks or AppInit DLLs
        Mitigate(10, 1 | 2); // ProcessImageLoadPolicy: no DLLs from the network or from low-integrity places
        // Only the native build can do without generating code.
        if (!RuntimeFeature.IsDynamicCodeSupported) Mitigate(2, 1); // ProcessDynamicCodePolicy
        return lowered;
    }

    private static bool LowerIntegrity()
    {
        if (!OpenProcessToken(-1, 0x0080 | 0x0008, out nint token)) return false; // ADJUST_DEFAULT | QUERY
        try
        {
            // S-1-16-4096, "Low Mandatory Level"
            byte* sid = stackalloc byte[12] { 1, 1, 0, 0, 0, 0, 0, 16, 0, 0x10, 0, 0 };
            var label = new SidAndAttributes { Sid = (nint)sid, Attributes = 0x20 }; // SE_GROUP_INTEGRITY
            return SetTokenInformation(token, 25 /* TokenIntegrityLevel */, &label, (uint)sizeof(SidAndAttributes) + 12);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static void RemovePrivileges()
    {
        if (!OpenProcessToken(-1, 0x0020 | 0x0008, out nint token)) return; // ADJUST_PRIVILEGES | QUERY
        try
        {
            const int Room = 4096;
            byte* list = stackalloc byte[Room]; // TOKEN_PRIVILEGES: a count, then 12 bytes each
            if (!GetTokenInformation(token, 3 /* TokenPrivileges */, list, Room, out _)) return;
            uint count = *(uint*)list;
            for (uint i = 0; i < count; i++) *(uint*)(list + 4 + i * 12 + 8) = 4; // SE_PRIVILEGE_REMOVED
            AdjustTokenPrivileges(token, false, list, 0, 0, 0);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static void Mitigate(int policy, uint flags) => SetProcessMitigationPolicy(policy, &flags, sizeof(uint));

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public nint Sid;
        public uint Attributes;
    }

    [LibraryImport("advapi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetTokenInformation(nint token, int kind, void* information, uint length);

    [LibraryImport("advapi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int kind, void* information, uint length, out uint needed);

    [LibraryImport("advapi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, void* state, uint length, nint previous, nint needed);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessMitigationPolicy(int policy, void* buffer, nuint length);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
