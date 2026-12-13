using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

// The worker owns PDFium. Commands arrive on stdin, replies leave on stdout,
// and pixels are rendered straight into the shared memory block.
internal static unsafe class Worker
{
    [DllImport("kernel32")]
    private static extern uint SetErrorMode(uint mode);

    public static int Run(string mapName)
    {
        var input = new BinaryReader(Console.OpenStandardInput());
        var output = new BinaryWriter(Console.OpenStandardOutput());

        using var map = MemoryMappedFile.OpenExisting(mapName);
        using var view = map.CreateViewAccessor();
        byte* shared = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref shared);
        long capacity = view.Capacity;

        // Without this, Windows Error Reporting holds a crashed worker open for seconds.
        if (Environment.GetEnvironmentVariable("SPIKE_KEEP_WER") is null)
            SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        Pdfium.FPDF_InitLibrary();
        nint document = 0;
        var junk = Array.Empty<byte>();
        output.Write("ready");
        output.Flush();

        while (true)
        {
            string command;
            try { command = input.ReadString(); }
            catch (EndOfStreamException) { return 0; } // host is gone

            switch (command)
            {
                case "open":
                {
                    var path = input.ReadString();
                    if (document != 0) Pdfium.FPDF_CloseDocument(document);
                    document = Pdfium.FPDF_LoadDocument(path, null);
                    output.Write(document != 0 ? Pdfium.FPDF_GetPageCount(document) : -(int)Pdfium.FPDF_GetLastError());
                    break;
                }
                case "render":
                {
                    int index = input.ReadInt32(), width = input.ReadInt32();
                    var clock = Stopwatch.StartNew();
                    var page = Pdfium.FPDF_LoadPage(document, index);
                    if (page == 0) { output.Write(0); output.Write(0); output.Write(0d); break; }
                    int height = (int)MathF.Round(width * Pdfium.FPDF_GetPageHeightF(page) / Pdfium.FPDF_GetPageWidthF(page));
                    if ((long)width * height * 4 > capacity) throw new InvalidOperationException("bitmap too large");
                    var bitmap = Pdfium.FPDFBitmap_CreateEx(width, height, Pdfium.Bgra, shared, width * 4);
                    Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                    Pdfium.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Pdfium.Annotations);
                    Pdfium.FPDFBitmap_Destroy(bitmap);
                    Pdfium.FPDF_ClosePage(page);
                    output.Write(width);
                    output.Write(height);
                    output.Write(clock.Elapsed.TotalMilliseconds);
                    break;
                }
                case "ping":
                    output.Write(0);
                    break;
                case "send": // the alternative being compared: pixels through the pipe
                {
                    int length = input.ReadInt32();
                    if (junk.Length != length) junk = new byte[length];
                    output.Write(junk);
                    break;
                }
                case "crash": // stands in for a native crash inside PDFium
                    Marshal.WriteInt32(unchecked((nint)0x7FFF_FFFF_0000), 1);
                    break;
                default:
                    return 1;
            }
            output.Flush();
        }
    }
}
