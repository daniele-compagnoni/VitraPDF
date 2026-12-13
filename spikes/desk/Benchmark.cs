using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DeskSpike;

// Drives the same code the pointer drives, once per frame, and times the frames.
internal sealed partial class DeskWindow
{
    private async Task RunBenchmarkAsync(string path)
    {
        var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
        EnumDisplaySettings(null, -1, ref mode);
        double frame = 1000.0 / mode.Frequency;

        var report = new StringBuilder($"display {mode.Width}x{mode.Height} at {mode.Frequency} Hz, one frame is {frame:F2} ms\n");
        report.AppendLine($"window {_viewport.ActualWidth:F0}x{_viewport.ActualHeight:F0} effective pixels");

        foreach (var (count, shadows) in Environment.GetEnvironmentVariable("SPIKE_COMPARE_ONLY") is null ? new[] { (200, true), (200, false), (500, true), (1000, true) } : [])
        {
            var clock = Stopwatch.StartNew();
            Build(count, shadows);
            await MeasureAsync(0.3, _ => { }, frame);
            report.AppendLine($"\n## {count} cards, shadows {(shadows ? "on" : "off")}, built in {clock.ElapsedMilliseconds} ms");
            report.AppendLine("scenario                          fps   median    p95     max   late%   our work");

            async Task Scenario(string name, Action<double> step)
            {
                var r = await MeasureAsync(3, step, frame);
                report.AppendLine($"{name,-32} {r.Fps,4:F0} {r.Median,8:F2} {r.P95,6:F2} {r.Max,7:F1} {r.Late,6:F1} {r.Work,8:F2} ms");
            }

            static double Swing(double t) => Math.Sin(t * 4) * 300;

            await Scenario("idle", _ => { });
            foreach (int moving in new[] { 1, 50, count })
            {
                var set = _cards.Take(moving).Select(c => (Card: c, c.X, c.Y)).ToList();
                foreach (var (card, _, _) in set) { card.Selected = true; card.Lift(true); Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(card.View, ++_topZ); }
                await Scenario($"drag {moving}", t => { foreach (var (card, x, y) in set) card.MoveTo(x + Swing(t), y + Swing(t) / 3); });
                foreach (var (card, x, y) in set) { card.MoveTo(x, y); card.Selected = false; card.Lift(false); }
            }

            // The same 50-card drag through layout (Canvas.Left/Top), for comparison.
            var slow = _cards.Take(50).Select(c => (Card: c, c.X, c.Y)).ToList();
            foreach (var (card, x, y) in slow) { card.MoveTo(0, 0); card.MoveTo(x, y, useLayout: true); }
            await Scenario("drag 50 using layout instead", t => { foreach (var (card, x, y) in slow) card.MoveTo(x + Swing(t), y + Swing(t) / 3, useLayout: true); });
            foreach (var (card, x, y) in slow) { card.MoveTo(0, 0, useLayout: true); card.MoveTo(x, y); }

            await Scenario("pan", t => { _camera.TranslateX = Swing(t) - 300; _camera.TranslateY = Swing(t) / 3; });
            _camera.TranslateX = _camera.TranslateY = 0;

            var middle = new Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2);
            await Scenario("zoom", t =>
            {
                var s = 0.65 + 0.35 * Math.Cos(t * 3);
                _camera.ScaleX = _camera.ScaleY = s;
                _camera.TranslateX = middle.X * (1 - s);
                _camera.TranslateY = middle.Y * (1 - s);
            });
            _camera.ScaleX = _camera.ScaleY = 1;
            _camera.TranslateX = _camera.TranslateY = 0;

            _pressed = new Point(4, 4);
            _selectedAtPress = [];
            _band.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            await Scenario("rubber band", t =>
            {
                var grow = (1 - Math.Cos(t * 3)) / 2;
                UpdateBand(new Point(4 + grow * _viewport.ActualWidth, 4 + grow * _viewport.ActualHeight));
            });
            _band.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }

        File.WriteAllText(path, report.ToString());
        try { await CompareTechniquesAsync(report, frame, path); }
        catch (Exception error) { report.AppendLine($"FAILED: {error}"); }

        using var process = Process.GetCurrentProcess();
        report.AppendLine($"\nmemory at the end (1000 cards): {process.PrivateMemorySize64 / 1e6:F0} MB private");
        File.WriteAllText(path, report.ToString());
        Close();
    }

    // Ways of moving many things at once, to find one that keeps up.
    private async Task CompareTechniquesAsync(StringBuilder report, double frame, string path)
    {
        static double Swing(double t) => Math.Sin(t * 4) * 300;

        await CompareCameraAsync(report, frame);
        File.WriteAllText(path, report.ToString());
        if (Environment.GetEnvironmentVariable("SPIKE_CAMERA_ONLY") is not null) return;

        foreach (var (count, cache) in new[] { (200, false), (500, false) })
        {
            Build(count, shadows: true);
            if (cache) foreach (var card in _cards) card.View.CacheMode = new BitmapCache();
            await MeasureAsync(0.5, _ => { }, frame);
            report.AppendLine($"\n## techniques, {count} cards, bitmap cache {(cache ? "on" : "off")}");

            async Task Scenario(string name, Action<double> step)
            {
                File.WriteAllText(path + ".progress", report.ToString() + $"running: {name}");
                var r = await MeasureAsync(3, step, frame);
                report.AppendLine($"{name,-44} {r.Fps,4:F0} fps  median {r.Median,6:F2}  p95 {r.P95,6:F2}  max {r.Max,6:F1}");
            }

            await Scenario("pan: render transform", t => _camera.TranslateX = Swing(t) - 300);
            _camera.TranslateX = 0;
            await Scenario("pan: Translation property", t => _world.Translation = new System.Numerics.Vector3((float)(Swing(t) - 300), 0, 0));
            _world.Translation = default;
            await Scenario("zoom: Scale property", t => { var s = (float)(0.65 + 0.35 * Math.Cos(t * 3)); _scaler.Scale = new System.Numerics.Vector3(s, s, 1); });
            _scaler.Scale = System.Numerics.Vector3.One;

            var homes = _cards.Select(c => (c.X, c.Y)).ToList();
            void MoveEach(double t) { for (int i = 0; i < _cards.Count; i++) _cards[i].MoveTo(homes[i].X + Swing(t), homes[i].Y + Swing(t) / 3); }
            await Scenario("drag all: each card set every frame", MoveEach);
            MoveEach(0);
            await Scenario("pan again, after moving every card", t => _camera.TranslateX = Swing(t) - 300);
            _camera.TranslateX = 0;
            await MeasureAsync(2, _ => { }, frame);
            await Scenario("pan again, after 2 s of rest", t => _camera.TranslateX = Swing(t) - 300);
            _camera.TranslateX = 0;

            // All cards follow one shared value; the compositor does the moving.
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            var drag = compositor.CreatePropertySet();
            drag.InsertVector3("Offset", default);
            var clock = Stopwatch.StartNew();
            foreach (var card in _cards)
            {
                var follow = compositor.CreateExpressionAnimation("home + drag.Offset");
                follow.SetVector3Parameter("home", card.View.Translation);
                follow.SetReferenceParameter("drag", drag);
                follow.Target = "Translation";
                card.View.StartAnimation(follow);
            }
            report.AppendLine($"starting {count} follow animations took {clock.Elapsed.TotalMilliseconds:F1} ms");
            await Scenario("drag all: shared animation", t => drag.InsertVector3("Offset", new((float)Swing(t), (float)Swing(t) / 3, 0)));
            var stop = compositor.CreateExpressionAnimation("0");
            stop.Target = "Translation";
            foreach (var card in _cards) card.View.StopAnimation(stop);

            // All cards inside one container, and only the container moves.
            var group = new Microsoft.UI.Xaml.Controls.Canvas();
            clock.Restart();
            foreach (var card in _cards) { _world.Children.Remove(card.View); group.Children.Add(card.View); }
            _world.Children.Add(group);
            report.AppendLine($"moving {count} cards into one container took {clock.Elapsed.TotalMilliseconds:F1} ms");
            await MeasureAsync(0.5, _ => { }, frame);
            await Scenario("drag all: one container", t => group.Translation = new((float)Swing(t), (float)Swing(t) / 3, 0));

            // Only what is on screen is drawn.
            group.Translation = default;
            int visible = 0;
            foreach (var card in _cards)
            {
                bool inside = card.X < _viewport.ActualWidth + 300 && card.Y < _viewport.ActualHeight + 100;
                card.View.Visibility = inside ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
                if (inside) visible++;
            }
            await MeasureAsync(0.5, _ => { }, frame);
            await Scenario($"pan: only {visible} nearby cards shown", t => _world.Translation = new((float)(Swing(t) - 300), 0, 0));
            _world.Translation = default;
        }
    }

    // Pan and zoom: which direction is costly, and does letting the compositor drive help?
    private async Task CompareCameraAsync(StringBuilder report, double frame)
    {
        static float Swing(double t) => (float)(Math.Sin(t * 4) * 300);
        static float Zoom(double t) => (float)(0.65 + 0.35 * Math.Cos(t * 3));

        foreach (int count in new[] { 200, 500 })
        {
            Build(count, shadows: true);
            await MeasureAsync(0.5, _ => { }, frame);
            report.AppendLine($"\n## camera, {count} cards");

            async Task Scenario(string name, Action<double> step)
            {
                var r = await MeasureAsync(3, step, frame);
                report.AppendLine($"{name,-44} {r.Fps,4:F0} fps  median {r.Median,6:F2}  p95 {r.P95,6:F2}  max {r.Max,6:F1}");
            }

            await Scenario("property: pan sideways", t => _world.Translation = new(Swing(t) - 300, 0, 0));
            await Scenario("property: pan up and down", t => _world.Translation = new(0, Swing(t) / 3, 0));
            await Scenario("property: pan diagonally", t => _world.Translation = new(Swing(t) - 300, Swing(t) / 3, 0));
            _world.Translation = default;
            await Scenario("property: zoom", t => { var s = Zoom(t); _scaler.Scale = new(s, s, 1); });
            _scaler.Scale = System.Numerics.Vector3.One;

            // The same functions the pointer handlers call.
            _world.RenderTransform = null;
            var middle = new Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2);
            await Scenario("app code: pan diagonally", t => SetCamera(Swing(t) - 300, Swing(t) / 3, 1));
            SetCamera(0, 0, 1);
            await Scenario("app code: zoom", t => ZoomAt(middle, Zoom(t) / _zoom));
            SetCamera(0, 0, 1);
            CommitCamera();

            BeginDrag(_cards);
            await Scenario("app code: drag all", t => DragTo(Swing(t), Swing(t) / 3));
            DragTo(40, 30);
            var first = (_cards[0].X, _cards[0].Y);
            EndDrag();
            report.AppendLine($"cards land where released: {_cards[0].X - first.X == 40 && _cards[0].Y - first.Y == 30}, position written back: {_cards[0].View.Translation.X == (float)_cards[0].X}");
            _world.RenderTransform = _camera;
        }
    }
    private sealed record Result(double Fps, double Median, double P95, double Max, double Late, double Work);

    private static Task<Result> MeasureAsync(double seconds, Action<double> step, double frame)
    {
        var done = new TaskCompletionSource<Result>();
        var clock = Stopwatch.StartNew();
        var intervals = new List<double>();
        var work = new List<double>();
        double last = -1;

        void OnFrame(object? sender, object e)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (last >= 0) intervals.Add(now - last);
            last = now;
            step(now / 1000);
            work.Add(clock.Elapsed.TotalMilliseconds - now);
            if (now < seconds * 1000 || intervals.Count < 2) return;

            CompositionTarget.Rendering -= OnFrame;
            var sorted = intervals.Order().ToList();
            done.SetResult(new Result(
                1000 * intervals.Count / intervals.Sum(),
                sorted[sorted.Count / 2],
                sorted[(int)(sorted.Count * 0.95)],
                sorted[^1],
                100.0 * sorted.Count(i => i > frame * 1.5) / sorted.Count,
                work.Average()));
        }

        CompositionTarget.Rendering += OnFrame;
        return done.Task;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 220)]
    private struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(184)] public int Frequency;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    private static extern bool EnumDisplaySettings(string? device, int mode, ref DevMode settings);
}
