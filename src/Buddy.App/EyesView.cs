using System.Windows;
using System.Windows.Media;
using Buddy.Core.Desktop;

namespace Buddy.App;

/// <summary>
/// Buddy's live eyes: two white eyes with dark pupils drawn directly with a DrawingContext over the eyeless body
/// sprite. Pupils roll toward <see cref="Look"/>; <see cref="Openness"/> drives blinking. No child elements and
/// frozen brushes; it only re-renders when the pose, look or openness actually changes.
/// </summary>
internal sealed class EyesView : FrameworkElement
{
    private static readonly Brush Sclera = Freeze(new SolidColorBrush(Colors.White));
    private static readonly Pen ScleraEdge = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(70, 0, 40, 40))), 1));
    private static readonly Brush Glint = Freeze(new SolidColorBrush(Colors.White));
    private static readonly Brush SoftGlint = Freeze(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)));
    private Brush _pupil = Freeze(new SolidColorBrush(Color.FromRgb(0x1F, 0x2B, 0x40)));
    private EyePose _pose = BuddyRig.Idle(0);
    private Vector _look;
    private double _openness = 1;

    public EyesView() => IsHitTestVisible = false;

    public EyePose Pose
    {
        get => _pose;
        set { if (value != _pose) { _pose = value; InvalidateVisual(); } }
    }

    /// <summary>Pupil offset in sprite pixels (clamped to <see cref="BuddyRig.MaxLook"/>).</summary>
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

    public void SetPupilColor(Color c)
    {
        _pupil = Freeze(new SolidColorBrush(c));
        InvalidateVisual();
    }

    /// <summary>Screen-independent eye centre in this element's coordinates (DIPs).</summary>
    public Point EyeCenter(int side)
    {
        double k = ActualWidth / BuddyRig.FrameSize;
        return new Point((BuddyRig.CenterX + side * BuddyRig.EyeOffsetX) * k, BuddyRig.EyeCenterY(_pose) * k);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0) return;
        double k = ActualWidth / BuddyRig.FrameSize;
        dc.PushTransform(new ScaleTransform(k, k));
        double open = _pose.Open * _openness;
        double ey = BuddyRig.EyeCenterY(_pose);
        foreach (int side in stackalloc int[] { -1, 1 })
        {
            double ex = BuddyRig.CenterX + side * BuddyRig.EyeOffsetX;
            double s = _pose.Scale;
            var scleraGeo = new EllipseGeometry(new Point(ex, ey), BuddyRig.ScleraRx * s, Math.Max(1.4, BuddyRig.ScleraRy * s * open));
            dc.DrawGeometry(Sclera, ScleraEdge, scleraGeo);
            dc.PushClip(scleraGeo);
            var c = new Point(ex + _look.X, ey + _look.Y * open);
            dc.DrawEllipse(_pupil, null, c, BuddyRig.PupilRx * s, BuddyRig.PupilRy * s);
            dc.DrawEllipse(Glint, null, new Point(c.X - 2.2 * s, c.Y - 3.2 * s), 2.3 * s, 2.3 * s);
            dc.DrawEllipse(SoftGlint, null, new Point(c.X + 2.4 * s, c.Y + 2.8 * s), 1.1 * s, 1.1 * s);
            dc.Pop();
        }
        dc.Pop();
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
