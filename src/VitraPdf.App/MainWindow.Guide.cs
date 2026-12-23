using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VitraPdf.App.Reader;
using VitraPdf.App.Views;
using VitraPdf.Core;

namespace VitraPdf.App;

// The guide: a place to read what the app does, and buttons that do it.
public sealed partial class MainWindow
{
    private const string IntroVersion = "1.1";

    private const string SampleName = "Welcome to VitraPDF.pdf";

    private readonly GuideView _guide = new();

    private void ConnectGuide()
    {
        _guide.TryRequested += TryFromGuide;
        _guide.TourRequested += (_, _) => StartTour();
        _home.TourRequested += (_, _) => StartTour();
        _home.GuideRequested += (_, _) => Visit("guide");
        _home.IntroSeen += (_, _) => Save(Program.Settings with { IntroSeen = IntroVersion });
        _settingsView.TourRequested += (_, _) => StartTour();
        _settingsView.GuideRequested += (_, _) => Visit("guide");
        _home.OfferIntro(Program.Settings.IntroSeen != IntroVersion);
    }

    private void OnGuideKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Visit("guide");
    }

    private void TryFromGuide(GuideAction action)
    {
        switch (action)
        {
            case GuideAction.OpenFile: PickFiles(); return;
            case GuideAction.Desk: Visit("desk"); return;
            case GuideAction.Library: Visit("library"); return;
            case GuideAction.Palette: OpenPalette(); return;
            case GuideAction.None: return;
        }
        // The rest act on a document: the one shown last, or a practice one when there is none.
        if (Tabs.TabItems.Count == 0) OpenSample();
        else
        {
            var tab = Tabs.SelectedItem as TabViewItem ?? (TabViewItem)Tabs.TabItems[^1];
            Tabs.SelectedItem = tab;
            ShowDocument((string)tab.Tag);
        }
        WhenReady(reader => reader.Guide(action));
    }

    /// <summary>Opens the practice document. It is a copy in the temporary folder, so nothing of the reader's is touched.</summary>
    private void OpenSample()
    {
        var path = SamplePath();
        if (TabOf(path) is null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, SamplePdf.Make(SamplePages(), Strings.Get("SampleTitle")));
            }
            catch (IOException e)
            {
                Log.Warning(e, "The practice document could not be written");
                return;
            }
        }
        Open([path]);
    }

    private static string SamplePath() => Path.Combine(Path.GetTempPath(), "VitraPDF", SampleName);

    private static List<SamplePage> SamplePages() => Enumerable.Range(1, 6)
        .Select(i => new SamplePage(
            Strings.Get($"SamplePage{i}Heading"),
            Strings.Get($"SamplePage{i}Body").Split('\n', StringSplitOptions.RemoveEmptyEntries)))
        .ToList();

    /// <summary>Runs something once the document on show has its pages, for up to a few seconds.</summary>
    private void WhenReady(Action<ReaderView> run)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(120);
        int tries = 0;
        timer.Tick += (_, _) =>
        {
            if (Page.Content is ReaderView { IsReady: true } reader)
            {
                timer.Stop();
                run(reader);
            }
            else if (++tries > 80) timer.Stop();
        };
        timer.Start();
    }
}
