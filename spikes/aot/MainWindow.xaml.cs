using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;

namespace AotSpike;

public partial class ReportModel : ObservableObject
{
    [ObservableProperty]
    public partial string Report { get; set; } = "";
}

/// <summary>Shows a page, then exercises each library. Arguments: --pdf file --out file [--close].</summary>
public sealed partial class MainWindow : Window
{
    public ReportModel Model { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        var arguments = Environment.GetCommandLineArgs();
        string? Value(string name) => Array.IndexOf(arguments, name) is var i && i >= 0 && i + 1 < arguments.Length ? arguments[i + 1] : null;
        var pdf = Value("--pdf")!;
        var output = Value("--out")!;

        Root.Loaded += (_, _) =>
        {
            PageImage.Source = RenderFirstPage(pdf);
            int frames = 0;
            void OnFrame(object? sender, object e)
            {
                if (++frames < 2) return; // the second callback: the first frame with the page has been drawn
                CompositionTarget.Rendering -= OnFrame;
                using var process = Process.GetCurrentProcess();
                var startup = (DateTime.Now - process.StartTime).TotalMilliseconds;

                var lines = new List<string> { $"startup {startup:F0}", $"dynamic code {RuntimeFeature.IsDynamicCodeSupported}" };
                Try(lines, "qpdf", () => { using var q = Qpdf.Open(pdf); return $"{q.PageCount} pages"; });
                Try(lines, "signing", Sign);
                Try(lines, "sqlite fts5", Search);
                Try(lines, "serilog", () => Log(output + ".log"));
                process.Refresh();
                lines.Add($"memory {process.PrivateMemorySize64 / 1_000_000}");
                Model.Report = string.Join('\n', lines);
                File.WriteAllLines(output, lines);
                if (arguments.Contains("--close")) DispatcherQueue.TryEnqueue(Close);
            }
            CompositionTarget.Rendering += OnFrame;
        };
    }

    private static void Try(List<string> lines, string name, Func<string> check)
    {
        try { lines.Add($"{name}: ok, {check()}"); }
        catch (Exception error) { lines.Add($"{name}: FAILED {error.GetType().Name} {error.Message.Split('\n')[0]}"); }
    }

    private static string Sign()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=spike", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        var cms = new SignedCms(new ContentInfo("data"u8.ToArray()), detached: true);
        cms.ComputeSignature(new CmsSigner(certificate));
        var check = new SignedCms(new ContentInfo("data"u8.ToArray()), detached: true);
        check.Decode(cms.Encode());
        check.CheckSignature(verifySignatureOnly: true);
        return "signed and checked";
    }

    private static string Search()
    {
        using var database = new SqliteConnection("Data Source=:memory:");
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = "CREATE VIRTUAL TABLE t USING fts5(body); INSERT INTO t VALUES ('a phrase inside a document'); SELECT count(*) FROM t WHERE t MATCH 'phrase';";
        return $"{command.ExecuteScalar()} match";
    }

    private static string Log(string path)
    {
        using var logger = new LoggerConfiguration().WriteTo.File(path).CreateLogger();
        logger.Information("Opened {Pages} pages", 3);
        return "written";
    }

    private static unsafe WriteableBitmap RenderFirstPage(string path)
    {
        const int width = 1000, height = 1414;
        FPDF_InitLibrary();
        var document = FPDF_LoadDocument(path, null);
        var page = FPDF_LoadPage(document, 0);
        var pixels = new byte[width * height * 4];
        fixed (byte* buffer = pixels)
        {
            var bitmap = FPDFBitmap_CreateEx(width, height, 4, buffer, width * 4);
            FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, 0);
            FPDFBitmap_Destroy(bitmap);
        }
        FPDF_ClosePage(page);
        FPDF_CloseDocument(document);
        var image = new WriteableBitmap(width, height);
        pixels.AsBuffer().CopyTo(image.PixelBuffer);
        return image;
    }

    private const string Dll = "pdfium";
    [LibraryImport(Dll)] private static partial void FPDF_InitLibrary();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial nint FPDF_LoadDocument(string path, string? password);
    [LibraryImport(Dll)] private static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Dll)] private static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Dll)] private static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Dll)] private static unsafe partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Dll)] private static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Dll)] private static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Dll)] private static partial void FPDFBitmap_Destroy(nint bitmap);
}
