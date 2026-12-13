using Microsoft.UI.Xaml;

namespace DeskSpike;

public partial class App : Application
{
    private Window? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new DeskWindow(Options.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray()));
        _window.Activate();
    }
}

/// <param name="Spec">A PDF to take card thumbnails from.</param>
/// <param name="Bench">Where to write benchmark results; the app then drives itself and closes.</param>
internal sealed record Options(string? Spec, string? Bench, int Cards)
{
    public static Options Parse(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is var i && i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        return new Options(Value("--pdf"), Value("--bench"), int.TryParse(Value("--cards"), out var n) ? n : 200);
    }
}
