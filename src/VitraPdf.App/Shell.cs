using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Serilog;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;
using Windows.UI.StartScreen;

namespace VitraPdf.App;

/// <summary>Whether the app is running from its MSIX package, which some of Windows asks for.</summary>
internal static partial class Packaging
{
    public static bool IsPackaged { get; } = Check();

    private static bool Check()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, 0) != 15700; // APPMODEL_ERROR_NO_PACKAGE
    }

    [LibraryImport("kernel32")]
    private static partial int GetCurrentPackageFullName(ref uint length, nint name);
}

/// <summary>Says that a long job is done, when the user has gone to do something else.</summary>
internal static partial class Notifications
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(5);

    /// <param name="started">When the job began, in UTC. Short jobs say nothing.</param>
    public static void Finished(DateTime started, string message)
    {
        if (!Packaging.IsPackaged || DateTime.UtcNow - started < Long || InFront()) return;
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text/></binding></visual></toast>");
            xml.GetElementsByTagName("text")[0].AppendChild(xml.CreateTextNode(Strings.Get(message)));
            ToastNotificationManager.CreateToastNotifier().Show(new ToastNotification(xml));
        }
        catch (Exception error)
        {
            Log.Warning("A notification could not be shown: {Error}", error.GetType().Name);
        }
    }

    private static bool InFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int process);
        return process == Environment.ProcessId;
    }

    [LibraryImport("user32")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32")]
    private static partial uint GetWindowThreadProcessId(nint window, out int process);
}

/// <summary>Recent documents on the taskbar button's menu. Windows offers this to packaged apps.</summary>
internal static class RecentOnTaskbar
{
    private static readonly SemaphoreSlim OneAtATime = new(1);

    /// <summary>Makes the menu match the history, or empties it when no history is kept.</summary>
    public static void Refresh() => _ = Task.Run(async () =>
    {
        if (!Packaging.IsPackaged || !JumpList.IsSupported()) return;
        await OneAtATime.WaitAsync();
        try
        {
            var list = await JumpList.LoadCurrentAsync();
            list.SystemGroupKind = JumpListSystemGroupKind.None;
            list.Items.Clear();
            if (Program.Settings.KeepHistory && Program.Library is { } library)
                foreach (var document in library.Recent(8).Where(d => File.Exists(d.Path)))
                {
                    var item = JumpListItem.CreateWithArguments($"\"{document.Path}\"", Path.GetFileName(document.Path));
                    item.Description = document.Path;
                    item.GroupName = Strings.Get("JumpListRecent");
                    list.Items.Add(item);
                }
            await list.SaveAsync();
        }
        catch (Exception error)
        {
            Log.Warning("The taskbar menu could not be updated: {Error}", error.GetType().Name);
        }
        finally
        {
            OneAtATime.Release();
        }
    });
}

/// <summary>The Windows Share sheet, in both directions.</summary>
internal static class Sharing
{
    private static DataTransferManager? _manager;
    private static string? _offered;

    public static async void Send(nint window, string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            _offered = path;
            if (_manager is null)
            {
                _manager = DataTransferManagerInterop.GetForWindow(window);
                _manager.DataRequested += (sender, args) =>
                {
                    if (_offered is null) return;
                    var deferral = args.Request.GetDeferral();
                    _ = Fill(args.Request, _offered, deferral);
                };
            }
            DataTransferManagerInterop.ShowShareUIForWindow(window);
        }
        catch (Exception error)
        {
            Log.Warning("The share window could not be shown: {Error}", error.GetType().Name);
        }

        static async Task Fill(DataRequest request, string path, DataRequestDeferral deferral)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                request.Data.Properties.Title = file.Name;
                request.Data.SetStorageItems(new List<IStorageItem> { file });
            }
            catch (Exception error)
            {
                Log.Warning("A file could not be shared: {Error}", error.GetType().Name);
            }
            finally
            {
                deferral.Complete();
            }
        }
    }

    /// <summary>
    /// The PDFs another app shared with VitraPDF, if that is why it was started. They are copied
    /// into <paramref name="folder"/> first: what is shared is often a temporary file.
    /// </summary>
    public static string[] Received(string folder)
    {
        if (!Packaging.IsPackaged) return [];
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (activation.Kind != ExtendedActivationKind.ShareTarget || activation.Data is not IShareTargetActivatedEventArgs share) return [];
            var operation = share.ShareOperation;
            return Task.Run(async () =>
            {
                var kept = new List<string>();
                foreach (var file in (await operation.Data.GetStorageItemsAsync()).OfType<StorageFile>())
                {
                    if (!file.FileType.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(folder);
                    var target = await StorageFolder.GetFolderFromPathAsync(folder);
                    kept.Add((await file.CopyAsync(target, file.Name, NameCollisionOption.GenerateUniqueName)).Path);
                }
                operation.ReportCompleted();
                return kept.ToArray();
            }).GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Log.Warning("Shared files could not be received: {Error}", error.GetType().Name);
            return [];
        }
    }
}
