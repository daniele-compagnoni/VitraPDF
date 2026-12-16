using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;
using VitraPdf.Signing;

namespace VitraPdf.App;

public static partial class Program
{
    private static readonly object Gate = new();
    private static readonly List<string[]> Waiting = [];
    private static Action<string[]>? _deliver;

    /// <summary>Settings, logs and later the library. VITRAPDF_DATA moves it, for testing.</summary>
    internal static string DataFolder { get; } =
        Environment.GetEnvironmentVariable("VITRAPDF_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VitraPDF");

    internal static string LogFolder => Path.Combine(DataFolder, "logs");

    internal static SettingsStore SettingsFile { get; } = new(DataFolder);

    /// <summary>The settings in force. Change them through the window, which saves them.</summary>
    internal static AppSettings Settings { get; set; } = new();

    private static readonly Lazy<LibraryStore?> Store = new(() =>
    {
        try
        {
            return new LibraryStore(DataFolder);
        }
        catch (Exception error)
        {
            // Reading still works without it; positions and bookmarks do not.
            Log.Error("The library could not be opened: {Error}", error.GetType().Name);
            return null;
        }
    });

    internal static LibraryStore? Library => Store.Value;

    private static readonly DocumentReader Reading = new(() => WorkerConnection.StartProcess(Environment.ProcessPath!, WorkerArgument, quiet: true));

    private static readonly Lazy<LibraryIndexer?> Index = new(() =>
    {
        if (Library is not { } library) return null;
        var indexer = new LibraryIndexer(library, Reading.Read, EnergySaver, DataFolder);
        indexer.Changed += waiting =>
        {
            if (waiting == 0) Reading.Dispose(); // the worker's memory is not kept for the next time
        };
        indexer.Failed += error => Log.Warning("The library could not be brought up to date: {Error}", error.GetType().Name);
        return indexer;
    });

    /// <summary>Keeps the library in step with its folders. Null when there is no library.</summary>
    internal static LibraryIndexer? Indexer => Index.Value;

    /// <summary>Whether files are waiting to be opened from the command line.</summary>
    internal static bool HasFiles { get; private set; }

    /// <summary>Starting the program with this argument makes it a render worker instead of the app.</summary>
    private const string WorkerArgument = "--render-worker";

    private const string EditArgument = "--edit-worker";
    private const string InspectArgument = "--inspect-worker";
    private const string SignArgument = "--sign-worker";

    /// <summary>Prepares and reads signatures, each time in a process of its own.</summary>
    internal static ISignatureWork Signatures { get; } = new SignatureWorker(Environment.ProcessPath!, SignArgument);

    internal static Task<DocumentDetails?> InspectAsync(SourceFile file, CancellationToken cancel) =>
        EditHost.InspectInWorker(Environment.ProcessPath!, InspectArgument, file, cancel);

    internal static Task<PageMarks?> MarksAsync(SourceFile file, CancellationToken cancel) =>
        EditHost.MarksInWorker(Environment.ProcessPath!, InspectArgument, file, cancel);

    internal static Task<bool> SaveAttachmentAsync(SourceFile file, string name, string output) =>
        EditHost.SaveAttachmentInWorker(Environment.ProcessPath!, InspectArgument, file, name, output);

    /// <summary>Writes documents, each job in a process of its own.</summary>
    internal static JobRunner Editor { get; } = EditHost.InWorker(Environment.ProcessPath!, EditArgument);

    /// <summary>Private copies of documents being edited.</summary>
    internal static string WorkFolder => Path.Combine(DataFolder, "work");

    /// <summary>What the Desk has made and has not been saved elsewhere. It stays across restarts.</summary>
    internal static string ResultsFolder => Path.Combine(DataFolder, "results");

    /// <summary>Draws pages in worker processes.</summary>
    internal static RenderPool Renderer { get; } = new(() => WorkerConnection.StartProcess(Environment.ProcessPath!, WorkerArgument));

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [WorkerArgument, var map]) return Worker.Run(map);
        if (args is [EditArgument]) return EditHost.Run(Console.OpenStandardInput(), new PictureShrinker());
        if (args is [InspectArgument]) return EditHost.Inspect(Console.OpenStandardInput(), Console.OpenStandardOutput());
        if (args is [SignArgument]) return SignatureWorker.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

        var request = LaunchRequest.Parse(args, Environment.CurrentDirectory);
        if (Sharing.Received(Path.Combine(DataFolder, "received")) is { Length: > 0 } shared)
            request = new LaunchRequest(LaunchVerb.Open, shared);
        var files = request.ToArguments();
        var name = $"VitraPDF-{Process.GetCurrentProcess().SessionId}-{(uint)DataFolder.ToUpperInvariant().Aggregate(17, (h, c) => h * 31 + c):x8}";

        using var instance = SingleInstance.TryClaim(name);
        if (instance is null && SingleInstance.Send(name, files, id => AllowSetForegroundWindow(id))) return 0;

        StartLogging();
        if (instance is not null) ClearWorkFolder(); // only the first copy may: others share it
        // If the other copy did not answer, carry on as a normal window rather than do nothing.
        instance?.Listen(Receive);
        Receive(files);
        Renderer.WorkerFailed += error => Log.Warning("A render worker was replaced: {Error}", error.GetType().Name);
        Settings = SettingsFile.Load();
        HasFiles = request is { Verb: LaunchVerb.Open, Files.Count: > 0 };
        if (HasFiles) Renderer.Warm(); // start drawing while the window is still being built
        bool first = instance is not null;
        _ = Task.Run(() =>
        {
            _ = Library; // the window asks for last time's tabs as it opens
            if (first) ClearOldResults();
        });

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new GuardedContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });

        Reader.PrintJobs.Wait();
        if (Index.IsValueCreated) Index.Value?.Dispose();
        Reading.Dispose();
        Renderer.Dispose();
        if (Store.IsValueCreated) Store.Value?.Dispose();
        Log.Information("Closed");
        Log.CloseAndFlush();
        return 0;
    }

    /// <summary>Called once the window exists; files that arrived earlier are delivered first.</summary>
    internal static void Deliver(Action<string[]> handler)
    {
        lock (Gate)
        {
            _deliver = handler;
            Waiting.ForEach(handler);
            Waiting.Clear();
        }
    }

    private static void Receive(string[] files)
    {
        lock (Gate)
        {
            if (_deliver is null) Waiting.Add(files);
            else _deliver(files);
        }
    }

    private static void ClearWorkFolder()
    {
        try
        {
            if (Directory.Exists(WorkFolder)) Directory.Delete(WorkFolder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Old working copies could not be removed: {Error}", error.GetType().Name);
        }
    }

    /// <summary>Results no desk shows any more are kept a while, in case, and then removed.</summary>
    private static void ClearOldResults()
    {
        try
        {
            if (!Directory.Exists(ResultsFolder) || Library is not { } library) return;
            var shown = library.DeskStates().SelectMany(state => DeskState.FromJson(state).Cards)
                .SelectMany(card => card.Items).Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(ResultsFolder))
                if (!shown.Contains(file) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-14)) File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("Old results could not be removed: {Error}", error.GetType().Name);
        }
    }

    private static void StartLogging()
    {
        Log.Logger = new LoggerConfiguration()
            .WriteTo.File(Path.Combine(LogFolder, "vitrapdf-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
                formatProvider: System.Globalization.CultureInfo.InvariantCulture)
            .CreateLogger();
        // File names and paths are deliberately not logged.
        Log.Information("Started {Version} on {Windows}", typeof(Program).Assembly.GetName().Version, Environment.OSVersion.Version);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "Fatal error");
            CrashMarker.Leave();
            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task error");
            e.SetObserved();
        };
    }

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    /// <summary>Whether Windows is saving battery, so background work should wait.</summary>
    private static unsafe bool EnergySaver()
    {
        byte* status = stackalloc byte[12]; // SYSTEM_POWER_STATUS; the fourth byte says so
        return GetSystemPowerStatus(status) != 0 && status[3] == 1;
    }

    [LibraryImport("kernel32")]
    private static unsafe partial int GetSystemPowerStatus(byte* status);
}

/// <summary>
/// Sends the code after every await through the error guard. With the stock context, an error
/// thrown there ends the process at once, with no log and no crash screen.
/// </summary>
internal sealed class GuardedContext(DispatcherQueue queue) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => ((App)Application.Current).Post(queue, () => d(state));

    public override SynchronizationContext CreateCopy() => new GuardedContext(queue);
}

/// <summary>A file left behind by a crash, so the next start can say so.</summary>
internal static class CrashMarker
{
    private static string FilePath => Path.Combine(Program.DataFolder, "crashed");

    public static void Leave()
    {
        try
        {
            Directory.CreateDirectory(Program.DataFolder);
            File.WriteAllText(FilePath, "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning(error, "Could not record the crash");
        }
    }

    public static bool Take()
    {
        if (!File.Exists(FilePath)) return false;
        File.Delete(FilePath);
        return true;
    }
}
