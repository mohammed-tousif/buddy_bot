using System.Windows;
using System.Windows.Media;
using Buddy.Core.Desktop;

namespace Buddy.App;

/// <summary>
/// Buddy's live eyes: two glowing shapes drawn directly with a DrawingContext on the dark visor of the eyeless body
/// sprite. Open eyes are ovals that slide toward <see cref="Look"/> (with a bright spot that rolls further the same
/// way); smiling eyes are arcs (while speaking, or while the mouse is on him). <see cref="Openness"/> drives blinking.
/// No child elements and frozen brushes; it only re-renders when something actually changes.
/// </summary>
internal sealed class EyesView : FrameworkElement
{
    private sealed record Paint(Brush Core, Brush Halo, Brush Spot, Pen Arc, Pen ArcHalo);

    private static readonly Paint Bright = Make(Color.FromRgb(0x7D, 0xF9, 0xFF), 64, 215);
    private static readonly Paint Dimmed = Make(Color.FromRgb(0xA6, 0xC6, 0xCC), 34, 110);

    private EyePose _pose = BuddyRig.Idle(0);
    private Vector _look;
    private double _openness = 1;
    private bool _dim, _petted;

    public EyesView() => IsHitTestVisible = false;

    public EyePose Pose
    {
        get => _pose;
        set { if (value != _pose) { _pose = value; InvalidateVisual(); } }
    }

    /// <summary>Eye offset in sprite pixels (clamped to <see cref="BuddyRig.MaxLook"/>).</summary>
    public Vector Look
    {
        get => _look;
        set
        {
            if (value.Length > BuddyRig.MaxLook) value *= BuddyRig.MaxLook / value.Length;
            if ((value - _look).Length < 0.02) return;
            _look = value;
            InvalidateVisual();
        }
    }

    public double Openness
    {
        get => _openness;
        set { value = Math.Clamp(value, 0.08, 1); if (Math.Abs(value - _openness) > 0.001) { _openness = value; InvalidateVisual(); } }
    }

    /// <summary>Greyed-out eyes (muted).</summary>
    public bool Dim
    {
        get => _dim;
        set { if (value != _dim) { _dim = value; InvalidateVisual(); } }
    }

    /// <summary>The mouse is on Buddy: he smiles.</summary>
    public bool Petted
    {
        get => _petted;
        set { if (value != _petted) { _petted = value; InvalidateVisual(); } }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0) return;
        double k = ActualWidth / BuddyRig.FrameSize;
        dc.PushTransform(new ScaleTransform(k, k));
        var paint = _dim ? Dimmed : Bright;
        double s = _pose.Scale;
        double open = _pose.Open * _openness;
        bool happy = _pose.Happy || (_petted && !_dim);
        double ey = BuddyRig.EyeCenterY(_pose) + _look.Y;
        foreach (int side in stackalloc int[] { -1, 1 })
        {
            double ex = BuddyRig.CenterX + side * BuddyRig.EyeOffsetX + _look.X;
            if (happy)
            {
                double w = BuddyRig.ArcHalfWidth * s;
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    g.BeginFigure(new Point(ex - w, ey + 4 * s), false, false);
                    g.QuadraticBezierTo(new Point(ex, ey - 12 * s), new Point(ex + w, ey + 4 * s), true, true);
                }
                dc.DrawGeometry(null, paint.ArcHalo, arc);
                dc.DrawGeometry(null, paint.Arc, arc);
                continue;
            }
            double rx = BuddyRig.EyeRx * s, ry = Math.Max(1.5, BuddyRig.EyeRy * s * open);
            var c = new Point(ex, ey);
            dc.DrawEllipse(paint.Halo, null, c, rx + 3.5, ry + 3.5);
            dc.DrawEllipse(paint.Core, null, c, rx, ry);
            if (ry > 4)
            {
                // The bright spot leans further toward where he is looking, so the eye seems to roll.
                var spot = new Point(ex + _look.X * 0.45, ey + _look.Y * 0.45 * open);
                dc.DrawEllipse(paint.Spot, null, spot, rx * 0.42, ry * 0.42);
            }
        }
        dc.Pop();
    }

    private static Paint Make(Color core, byte haloAlpha, byte spotAlpha)
    {
        var coreBrush = Freeze(new SolidColorBrush(core));
        var halo = Freeze(new SolidColorBrush(Color.FromArgb(haloAlpha, core.R, core.G, core.B)));
        var spot = Freeze(new SolidColorBrush(Color.FromArgb(spotAlpha, 0xF2, 0xFF, 0xFF)));
        var arc = Freeze(new Pen(coreBrush, 5.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        var arcHalo = Freeze(new Pen(halo, 10.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        return new Paint(coreBrush, halo, spot, arc, arcHalo);
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
