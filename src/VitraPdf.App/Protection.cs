using System.Runtime.InteropServices;

namespace VitraPdf.App;

/// <summary>Encrypts small things kept on disk with Windows DPAPI, so only this Windows account can read them.</summary>
internal static unsafe partial class Protection
{
    private const int NoPrompt = 1; // CRYPTPROTECT_UI_FORBIDDEN

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Length;
        public nint Data;
    }

    /// <returns>Null when Windows could not do it.</returns>
    public static byte[]? Close(byte[] plain) => Run(plain, protect: true);

    /// <returns>Null when the bytes were not protected by this account.</returns>
    public static byte[]? Open(byte[] secret) => Run(secret, protect: false);

    private static byte[]? Run(byte[] input, bool protect)
    {
        fixed (byte* bytes = input)
        {
            var from = new Blob { Length = input.Length, Data = (nint)bytes };
            Blob to = default;
            bool done = protect
                ? CryptProtectData(&from, 0, 0, 0, 0, NoPrompt, &to) != 0
                : CryptUnprotectData(&from, 0, 0, 0, 0, NoPrompt, &to) != 0;
            if (!done) return null;
            try
            {
                return new ReadOnlySpan<byte>((void*)to.Data, to.Length).ToArray();
            }
            finally
            {
                LocalFree(to.Data);
            }
        }
    }

    [LibraryImport("crypt32")]
    private static partial int CryptProtectData(Blob* input, nint description, nint entropy, nint reserved, nint prompt, int flags, Blob* output);

    [LibraryImport("crypt32")]
    private static partial int CryptUnprotectData(Blob* input, nint description, nint entropy, nint reserved, nint prompt, int flags, Blob* output);

    [LibraryImport("kernel32")]
    private static partial nint LocalFree(nint memory);
}
