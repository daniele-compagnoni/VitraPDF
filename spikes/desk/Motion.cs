using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DeskSpike;

// The finding of this spike: while something is moving, hand the movement to the
// compositor and feed it one shared value. Setting positions from the UI thread
// every frame made XAML redo its work for every card, at a third of the frame rate.
// When the gesture ends, the final values are written back so hit testing is right.
internal sealed partial class DeskWindow
{
    private double _zoom = 1, _panX, _panY;
    private bool _cameraLive;
    private CompositionPropertySet? _motion;
    private readonly Dictionary<Card, Point> _dragStart = [];
    private Vector3 _dragBy;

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

    private void SetCamera(double x, double y, double zoom)
    {
        (_panX, _panY, _zoom) = (x, y, zoom);
        Motion.InsertVector3("Pan", new((float)x, (float)y, 0));
        Motion.InsertScalar("Zoom", (float)zoom);
        if (_cameraLive) return;
        _scaler.StartAnimation(Follow("motion.Pan", "Translation"));
        _scaler.StartAnimation(Follow("Vector3(motion.Zoom, motion.Zoom, 1)", "Scale"));
        _cameraLive = true;
    }

    private void CommitCamera()
    {
        if (!_cameraLive) return;
        _scaler.StopAnimation(Follow("motion.Pan", "Translation"));
        _scaler.StopAnimation(Follow("Vector3(motion.Zoom, motion.Zoom, 1)", "Scale"));
        _scaler.Translation = new((float)_panX, (float)_panY, 0);
        _scaler.Scale = new((float)_zoom, (float)_zoom, 1);
        _cameraLive = false;
    }

    private void ZoomAt(Point centre, double factor)
    {
        double zoom = Math.Clamp(_zoom * factor, 0.1, 4);
        factor = zoom / _zoom;
        SetCamera(centre.X - (centre.X - _panX) * factor, centre.Y - (centre.Y - _panY) * factor, zoom);
    }

    private void BeginDrag(IEnumerable<Card> cards)
    {
        _dragBy = default;
        Motion.InsertVector3("Drag", default);
        foreach (var card in cards)
        {
            _dragStart[card] = new Point(card.X, card.Y);
            Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(card.View, ++_topZ);
            card.Lift(true);
            var follow = Follow("home + motion.Drag", "Translation");
            follow.SetVector3Parameter("home", card.View.Translation);
            card.View.StartAnimation(follow);
        }
    }

    /// <summary>Offset from where the drag began, in desk units.</summary>
    private void DragTo(double x, double y)
    {
        _dragBy = new((float)x, (float)y, 0);
        Motion.InsertVector3("Drag", _dragBy);
    }

    private void EndDrag(bool keep = true)
    {
        foreach (var (card, start) in _dragStart)
        {
            card.View.StopAnimation(Follow("motion.Drag", "Translation"));
            card.MoveTo(start.X + (keep ? _dragBy.X : 0), start.Y + (keep ? _dragBy.Y : 0));
            card.Lift(false);
        }
        _dragStart.Clear();
    }
}