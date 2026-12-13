using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Core;
using Windows.Foundation;

namespace VitraPdf.Desk;

// While something moves, the movement is handed to the compositor, which is fed one shared value.
// Setting positions from the UI thread every frame makes XAML redo its work for every card, at a
// third of the frame rate (docs/spikes.md). When the gesture ends the final values are written back.
public sealed partial class DeskCanvas
{
    private double _zoom = 1, _panX, _panY;
    private bool _cameraLive;
    private CompositionPropertySet? _motion;
    private readonly List<Microsoft.UI.Xaml.FrameworkElement> _dragging = [];
    private Vector3 _dragBy;

    public double PanX => _panX;

    public double PanY => _panY;

    public double Zoom => _zoom;

    private CompositionPropertySet Motion
    {
        get
        {
            if (_motion is null)
            {
                _motion = CompositionTarget.GetCompositorForCurrentThread().CreatePropertySet();
                _motion.InsertVector3("Pan", default);
                _motion.InsertScalar("Zoom", 1);
                _motion.InsertVector3("Drag", default);
            }
            return _motion;
        }
    }

    private ExpressionAnimation Follow(string expression, string target)
    {
        var animation = Motion.Compositor.CreateExpressionAnimation(expression);
        animation.SetReferenceParameter("motion", Motion);
        animation.Target = target;
        return animation;
    }

    /// <summary>Looks at the desk from here at once, as when it is opened again.</summary>
    public void Look(double panX, double panY, double zoom)
    {
        SetCamera(panX, panY, Math.Clamp(zoom, Smallest, Largest));
        CommitCamera();
    }

    private void SetCamera(double x, double y, double zoom)
    {
        (_panX, _panY, _zoom) = (x, y, zoom);
        Motion.InsertVector3("Pan", new((float)x, (float)y, 0));
        Motion.InsertScalar("Zoom", (float)zoom);
        if (_cameraLive) return;
        _world.StartAnimation(Follow("motion.Pan", "Translation"));
        _world.StartAnimation(Follow("Vector3(motion.Zoom, motion.Zoom, 1)", "Scale"));
        _cameraLive = true;
    }

    private void CommitCamera()
    {
        if (!_cameraLive) return;
        _world.StopAnimation(Follow("motion.Pan", "Translation"));
        _world.StopAnimation(Follow("Vector3(motion.Zoom, motion.Zoom, 1)", "Scale"));
        _world.Translation = new((float)_panX, (float)_panY, 0);
        _world.Scale = new((float)_zoom, (float)_zoom, 1);
        _cameraLive = false;
    }

    private void ZoomAt(Point centre, double factor)
    {
        double zoom = Math.Clamp(_zoom * factor, Smallest, Largest);
        factor = zoom / _zoom;
        SetCamera(centre.X - (centre.X - _panX) * factor, centre.Y - (centre.Y - _panY) * factor, zoom);
    }

    /// <summary>Zooms about the middle of what is in view.</summary>
    public void ZoomBy(double factor)
    {
        ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);
        CommitCamera();
        CameraChanged?.Invoke();
    }

    /// <summary>Brings every card and zone into view, no larger than life.</summary>
    public void FitAll()
    {
        var all = _cards.Values.Where(Visible).Select(c => c.Bounds).Concat(_zones.Values.Select(z => z.Bounds)).ToArray();
        if (all.Length == 0) Look(0, 0, 1);
        else
        {
            double left = all.Min(r => r.Left), top = all.Min(r => r.Top);
            double width = all.Max(r => r.Right) - left;
            double height = all.Max(r => r.Bottom) - top;
            double zoom = Math.Clamp(Math.Min((ActualWidth - 48) / width, (ActualHeight - 48) / height), Smallest, 1);
            Look((ActualWidth - width * zoom) / 2 - left * zoom, (ActualHeight - height * zoom) / 2 - top * zoom, zoom);
        }
        CameraChanged?.Invoke();
    }

    /// <summary>Scrolls just far enough to show a card.</summary>
    public void Reveal(DeskCardView card) => Reveal(card.Bounds);

    /// <summary>Scrolls just far enough to show an area of the desk.</summary>
    public void Reveal(Rect area)
    {
        double left = area.X * _zoom + _panX, top = area.Y * _zoom + _panY;
        double width = area.Width * _zoom, height = area.Height * _zoom;
        double dx = left < 8 ? 8 - left : Math.Min(Math.Max(ActualWidth - 8 - (left + width), 8 - left), 0);
        double dy = top < 8 ? 8 - top : Math.Min(Math.Max(ActualHeight - 8 - (top + height), 8 - top), 0);
        if (dx == 0 && dy == 0) return;
        Look(_panX + dx, _panY + dy, _zoom);
        CameraChanged?.Invoke();
    }

    /// <summary>The desk coordinates of a point of the canvas.</summary>
    public Point ToDesk(Point point) => new((point.X - _panX) / _zoom, (point.Y - _panY) / _zoom);

    /// <param name="zone">A zone that moves with the cards, staying under all of them.</param>
    private void BeginDrag(IEnumerable<DeskCardView> cards, DeskZoneView? zone = null)
    {
        _dragBy = default;
        Motion.InsertVector3("Drag", default);
        int top = _cards.Count + _zones.Count;
        var moving = cards.OrderBy(Microsoft.UI.Xaml.Controls.Canvas.GetZIndex).Cast<Microsoft.UI.Xaml.FrameworkElement>().ToList();
        if (zone is not null) moving.Add(zone);
        foreach (var element in moving)
        {
            _dragging.Add(element);
            if (element is DeskCardView card)
            {
                Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(card, ++top);
                card.Lift(true);
            }
            var follow = Follow("home + motion.Drag", "Translation");
            follow.SetVector3Parameter("home", element.Translation);
            element.StartAnimation(follow);
        }
    }

    /// <summary>Offset from where the drag began, in desk units.</summary>
    private void DragTo(double x, double y)
    {
        _dragBy = new((float)x, (float)y, 0);
        Motion.InsertVector3("Drag", _dragBy);
    }

    private void EndDrag(bool keep, DeskZoneView? zone = null)
    {
        var elements = _dragging.ToArray();
        _dragging.Clear();
        foreach (var element in elements)
        {
            element.StopAnimation(Follow("home + motion.Drag", "Translation"));
            if (element is DeskCardView card) card.Lift(false);
            else if (element is DeskZoneView view) view.Translation = new((float)view.X, (float)view.Y, 0);
        }
        // The owner records the move and shows things in their new places.
        if (!keep || (_dragBy.X == 0 && _dragBy.Y == 0)) return;
        if (zone is null) Moved?.Invoke(_dragBy.X, _dragBy.Y);
        else ZoneMoved?.Invoke(zone.Kind, _dragBy.X, _dragBy.Y);
    }
}
