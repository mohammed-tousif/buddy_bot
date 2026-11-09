using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Buddy.Core.Desktop;

namespace Buddy.AssetGen;

/// <summary>
/// Generates Buddy's sprite strips (original vector drawing, no third-party art) and the app icon: a glowing cyan
/// helmet with a fin, ear cups and a dark visor that carries his face.
/// Each strip is one animation; frames are laid out horizontally at <see cref="Frame"/> px.
/// </summary>
internal static class Program
{
    private const int Frame = BuddyRig.FrameSize;

    /// <summary>Body shades, outer glow, the glowing face colour, the visor glass and the ear cups.</summary>
    private sealed record Palette(Color Light, Color Mid, Color Edge, Color Glow, Color Face, Color VisorTop, Color VisorBottom, Color Cup);

    private static readonly Palette Normal = new(Rgb("#C8FFFC"), Rgb("#58ECEF"), Rgb("#1FB3CB"), Rgb("#5CF2FF"), Rgb("#7DF9FF"), Rgb("#0C2740"), Rgb("#040B16"), Rgb("#0F3F58"));
    private static readonly Palette Muted = new(Rgb("#DCEDEE"), Rgb("#9CC8CC"), Rgb("#5E8E96"), Rgb("#A9D6DB"), Rgb("#A6C6CC"), Rgb("#1B2833"), Rgb("#0C141B"), Rgb("#2B4650"));
    private static readonly Palette Offline = new(Rgb("#E3E8EE"), Rgb("#A9B4C0"), Rgb("#66717E"), Rgb("#B9C3CE"), Rgb("#8E9AA8"), Rgb("#222932"), Rgb("#12161C"), Rgb("#3A434E"));

    private sealed record Pose(
        Palette Colors,
        double Bob = 0,
        double Squash = 0,
        double EyeOpen = 1,
        double EyeScale = 1,
        double LookX = 0,
        double LookY = 0,
        int Mouth = 0,
        bool ClosedEyes = false,
        bool SadBrows = false,
        Action<DrawingContext>? Extra = null,
        bool NoEyes = false,
        bool Happy = false);

    private static Pose FromRig(Palette c, EyePose e, double squash = 0, int mouth = 0, Action<DrawingContext>? extra = null) =>
        new(c, Bob: e.Bob, Squash: squash, EyeOpen: e.Open, EyeScale: e.Scale, LookX: e.LookX, LookY: e.LookY, Mouth: mouth, Extra: extra, NoEyes: true, Happy: e.Happy);

    [STAThread]
    private static int Main(string[] args)
    {
        var outDir = args.Length > 0 ? args[0] : Path.Combine("src", "Buddy.App", "Assets");
        var spriteDir = Path.Combine(outDir, "sprites");
        Directory.CreateDirectory(spriteDir);

        // Awake states are drawn WITHOUT eyes: the app draws live eyes that follow the cursor (see BuddyRig).
        Save(spriteDir, "idle", Enumerable.Range(0, BuddyRig.IdleFrames).Select(i => FromRig(Normal, BuddyRig.Idle(i), BuddyRig.IdleSquash(i))));
        Save(spriteDir, "listen", Enumerable.Range(0, BuddyRig.ListenFrames).Select(i => FromRig(Normal, BuddyRig.Listen(i), extra: dc => SoundRings(dc, i))));
        Save(spriteDir, "wait", Enumerable.Range(0, BuddyRig.WaitFrames).Select(i => FromRig(Normal, BuddyRig.Wait(i), extra: dc => ThinkingDots(dc, i))));
        Save(spriteDir, "speak", Enumerable.Range(0, BuddyRig.SpeakFrames).Select(i => FromRig(Normal, BuddyRig.Speak(i), BuddyRig.SpeakSquash(i), mouth: i)));
        Save(spriteDir, "muted", Enumerable.Range(0, BuddyRig.MutedFrames).Select(i => FromRig(Muted, BuddyRig.Muted(i))));
        Save(spriteDir, "sleep", Enumerable.Range(0, 4).Select(i => new Pose(Normal, Bob: 3 + Math.Sin(i / 4.0 * 2 * Math.PI) * 2, Squash: 0.04, ClosedEyes: true, Extra: dc => Zzz(dc, i))));
        Save(spriteDir, "offline", Enumerable.Range(0, 2).Select(i => new Pose(Offline, Bob: i * 1.0, EyeOpen: 0.6, SadBrows: true, Extra: dc => Cloud(dc, i))));

        WriteIcon(Path.Combine(outDir, "buddy.ico"), new Pose(Normal, Happy: true, Mouth: 2));
        if (args.Length > 1) WritePreview(args[1]);
        Console.WriteLine($"Assets written to {Path.GetFullPath(outDir)}");
        return 0;
    }

    private static void Save(string dir, string name, IEnumerable<Pose> poses)
    {
        var list = poses.ToList();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            for (int i = 0; i < list.Count; i++)
            {
                dc.PushTransform(new TranslateTransform(i * Frame, 0));
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, Frame, Frame)));
                DrawBuddy(dc, list[i]);
                dc.Pop();
                dc.Pop();
            }
        }
        var bmp = new RenderTargetBitmap(Frame * list.Count, Frame, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir, name + ".png"));
        enc.Save(fs);
    }

    private static void DrawBuddy(DrawingContext dc, Pose p)
    {
        double cx = BuddyRig.CenterX, cy = BuddyRig.BaseCenterY + p.Bob;
        double rx = BuddyRig.BodyRx * (1 + p.Squash), ry = BuddyRig.BodyRy * (1 - p.Squash);
        double top = cy - ry;
        var c = p.Colors;
        var edgePen = new Pen(new SolidColorBrush(Color.FromArgb(120, c.Edge.R, c.Edge.G, c.Edge.B)), 1.5);

        // Soft neon glow around the whole helmet.
        var glow = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(150, c.Glow.R, c.Glow.G, c.Glow.B), 0.55),
                new GradientStop(Color.FromArgb(60, c.Glow.R, c.Glow.G, c.Glow.B), 0.8),
                new GradientStop(Color.FromArgb(0, c.Glow.R, c.Glow.G, c.Glow.B), 1),
            },
        };
        dc.DrawEllipse(glow, null, new Point(cx, cy - 2), rx + 26, ry + 26);

        // Fin on top, leaning to the right.
        var fin = Geometry.Parse(Inv($"M {cx - 20},{top + 9} C {cx - 23},{top - 18} {cx - 2},{top - 41} {cx + 30},{top - 46} C {cx + 19},{top - 30} {cx + 23},{top - 10} {cx + 19},{top + 9} Z"));
        dc.DrawGeometry(new LinearGradientBrush(c.Light, c.Mid, 90), new Pen(edgePen.Brush, 3) { LineJoin = PenLineJoin.Round }, fin);

        // Ear cups: a dark cup tucked behind the helmet and a glowing disc on the outside.
        foreach (int side in new[] { -1, 1 })
        {
            double earY = cy + 4;
            dc.DrawEllipse(new SolidColorBrush(c.Cup), null, new Point(cx + side * (rx + 2), earY), 13, 20);
            var disc = new Point(cx + side * (rx + 8), earY);
            dc.DrawEllipse(new SolidColorBrush(c.Mid), new Pen(new SolidColorBrush(c.Light), 2), disc, 8.5, 15.5);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(170, c.Edge.R, c.Edge.G, c.Edge.B)), 1.6), disc, 4.2, 10);
        }

        // Helmet body: a soft squircle, a little flatter underneath.
        var bodyBrush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.34, 0.22),
            Center = new Point(0.45, 0.4),
            RadiusX = 0.8,
            RadiusY = 0.8,
            GradientStops = { new GradientStop(c.Light, 0), new GradientStop(c.Mid, 0.5), new GradientStop(c.Edge, 1) },
        };
        dc.DrawGeometry(bodyBrush, edgePen, Blob(cx, cy, rx, ry, 0.6, 0.68));

        // Glossy highlight, top-left.
        dc.PushTransform(new RotateTransform(-28, cx - 31, cy - 33));
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(205, 255, 255, 255)), null, new Point(cx - 31, cy - 33), 12, 6.5);
        dc.Pop();

        // Dark visor.
        var visorRect = new Rect(cx - 51, cy - 22, 102, 58);
        var visor = new RectangleGeometry(visorRect, 28, 28);
        dc.DrawGeometry(new LinearGradientBrush(c.VisorTop, c.VisorBottom, 90), new Pen(new SolidColorBrush(Color.FromArgb(150, c.Edge.R, c.Edge.G, c.Edge.B)), 2), visor);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(70, c.Light.R, c.Light.G, c.Light.B)), 1), new RectangleGeometry(Rect.Inflate(visorRect, 1.5, 1.5), 29.5, 29.5));
        dc.PushTransform(new RotateTransform(-18, cx - 33, cy - 11));
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), null, new Point(cx - 33, cy - 11), 9, 3.6);
        dc.Pop();

        var face = new SolidColorBrush(c.Face);
        var faceHalo = new SolidColorBrush(Color.FromArgb(56, c.Face.R, c.Face.G, c.Face.B));

        // Blush marks: two little slanted dashes under each eye.
        var blushPen = new Pen(new SolidColorBrush(Color.FromArgb(175, c.Face.R, c.Face.G, c.Face.B)), 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        foreach (int side in new[] { -1, 1 })
        {
            double bx = cx + side * 35, by = cy + 19;
            dc.DrawLine(blushPen, new Point(bx - 5, by + 3), new Point(bx - 2, by - 3));
            dc.DrawLine(blushPen, new Point(bx + 1, by + 3), new Point(bx + 4, by - 3));
        }

        // Eyes (skipped for awake frames: the app draws live eyes that follow the cursor).
        foreach (int side in new[] { -1, 1 })
        {
            double ex = cx + side * BuddyRig.EyeOffsetX, ey = cy + BuddyRig.EyeOffsetY;
            if (p.ClosedEyes) DrawArcEye(dc, c.Face, ex, ey, p.EyeScale, smiling: false);
            else if (!p.NoEyes) DrawEye(dc, c.Face, ex + p.LookX * 0.8, ey + p.LookY * 0.8, p.EyeScale, p.EyeOpen, p.Happy);
            if (p.SadBrows)
            {
                dc.DrawLine(new Pen(face, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                    new Point(ex - 8 * side, ey - 15), new Point(ex + 6 * side, ey - 10.5));
            }
        }

        // Mouth: 0 = gentle smile, 1..3 = open (speech amplitude).
        double my = cy + 17;
        var linePen = new Pen(face, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var haloPen = new Pen(faceHalo, 7.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (p.Mouth == 0)
        {
            var smile = p.SadBrows
                ? Geometry.Parse(Inv($"M {cx - 7},{my + 5} Q {cx},{my - 1} {cx + 7},{my + 5}"))
                : Geometry.Parse(Inv($"M {cx - 7},{my} Q {cx},{my + 7} {cx + 7},{my}"));
            dc.DrawGeometry(null, haloPen, smile);
            dc.DrawGeometry(null, linePen, smile);
        }
        else
        {
            double w = 6 + p.Mouth * 1.6, h = 4 + p.Mouth * 4;
            var open = Geometry.Parse(Inv($"M {cx - w},{my} L {cx + w},{my} C {cx + w},{my + h} {cx - w},{my + h} {cx - w},{my} Z"));
            dc.DrawGeometry(null, haloPen, open);
            dc.DrawGeometry(face, new Pen(face, 2) { LineJoin = PenLineJoin.Round }, open);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), null, new Point(cx, my + h * 0.5), w * 0.42, h * 0.16);
        }

        p.Extra?.Invoke(dc);
    }

    /// <summary>Closed path through the four extremes of an ellipse; larger k makes that half squarer.</summary>
    private static Geometry Blob(double cx, double cy, double rx, double ry, double kTop, double kBottom) => Geometry.Parse(Inv(
        $"M {cx},{cy - ry} C {cx + rx * kTop},{cy - ry} {cx + rx},{cy - ry * kTop} {cx + rx},{cy} C {cx + rx},{cy + ry * kBottom} {cx + rx * kBottom},{cy + ry} {cx},{cy + ry} C {cx - rx * kBottom},{cy + ry} {cx - rx},{cy + ry * kBottom} {cx - rx},{cy} C {cx - rx},{cy - ry * kTop} {cx - rx * kTop},{cy - ry} {cx},{cy - ry} Z"));

    /// <summary>Glowing eye on the visor (same look as the app's live eyes in EyesView).</summary>
    private static void DrawEye(DrawingContext dc, Color face, double ex, double ey, double scale, double open, bool happy)
    {
        if (happy)
        {
            DrawArcEye(dc, face, ex, ey, scale, smiling: true);
            return;
        }
        double rx = BuddyRig.EyeRx * scale, ry = Math.Max(1.5, BuddyRig.EyeRy * scale * open);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(64, face.R, face.G, face.B)), null, new Point(ex, ey), rx + 3.5, ry + 3.5);
        dc.DrawEllipse(new SolidColorBrush(face), null, new Point(ex, ey), rx, ry);
        if (ry > 4) dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(215, 0xF2, 0xFF, 0xFF)), null, new Point(ex, ey), rx * 0.42, ry * 0.42);
    }

    /// <summary>Arc eye: an upward arc when smiling, a shallow downward one when asleep.</summary>
    private static void DrawArcEye(DrawingContext dc, Color face, double ex, double ey, double scale, bool smiling)
    {
        double w = BuddyRig.ArcHalfWidth * scale;
        var arc = smiling
            ? Geometry.Parse(Inv($"M {ex - w},{ey + 4 * scale} Q {ex},{ey - 12 * scale} {ex + w},{ey + 4 * scale}"))
            : Geometry.Parse(Inv($"M {ex - w},{ey - 1} Q {ex},{ey + 8 * scale} {ex + w},{ey - 1}"));
        byte alpha = (byte)(smiling ? 255 : 190);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha / 4), face.R, face.G, face.B)), 10.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(alpha, face.R, face.G, face.B)), smiling ? 5.2 : 3.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
    }

    private static void SoundRings(DrawingContext dc, int frame)
    {
        for (int k = 0; k < 2; k++)
        {
            double phase = (frame + k * 2) % 4 / 4.0;
            byte alpha = (byte)(210 * (1 - phase));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, 92, 242, 255)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double r = 82 + phase * 10;
            dc.DrawGeometry(null, pen, Arc(96, 113, r, 164, 196));
            dc.DrawGeometry(null, pen, Arc(96, 113, r, -16, 16));
        }
    }

    private static void ThinkingDots(DrawingContext dc, int frame)
    {
        for (int k = 0; k < 3; k++)
        {
            bool lit = frame % 3 == k;
            byte a = (byte)(lit ? 245 : 120);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(a, 255, 255, 255)), new Pen(new SolidColorBrush(Color.FromArgb(a, 31, 179, 203)), 1.5),
                new Point(142 + k * 15, 32 - (lit ? 4 : 0)), 5, 5);
        }
    }

    private static void Zzz(DrawingContext dc, int frame)
    {
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        for (int k = 0; k < 2; k++)
        {
            double t = (frame + k * 2) % 4 / 4.0;
            byte a = (byte)(230 * (1 - t));
            var text = new FormattedText("z", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 18 + t * 10,
                new SolidColorBrush(Color.FromArgb(a, 70, 130, 180)), 1.0);
            dc.DrawText(text, new Point(136 + t * 18, 46 - t * 26));
        }
    }

    private static void Cloud(DrawingContext dc, int frame)
    {
        var brush = new SolidColorBrush(Color.FromArgb(220, 230, 235, 242));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(220, 110, 120, 135)), 1.5);
        double y = 30 + frame;
        var g = new GeometryGroup();
        g.Children.Add(new EllipseGeometry(new Point(142, y), 12, 9));
        g.Children.Add(new EllipseGeometry(new Point(154, y - 6), 11, 10));
        g.Children.Add(new EllipseGeometry(new Point(165, y), 10, 8));
        dc.DrawGeometry(brush, pen, g);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(230, 200, 70, 80)), 2.5), new Point(140, y + 10), new Point(168, y - 14));
    }

    private static Geometry Arc(double cx, double cy, double r, double fromDeg, double toDeg)
    {
        Point P(double deg) => new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180));
        var fig = new PathFigure { StartPoint = P(fromDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(toDeg), new Size(r, r), 0, false, SweepDirection.Clockwise, true));
        return new PathGeometry([fig]);
    }

    /// <summary>Labelled preview of every state for the README, on a dark and a light desktop colour.</summary>
    private static void WritePreview(string path)
    {
        var states = new (string Label, Pose Pose)[]
        {
            ("idle", new Pose(Normal)),
            ("listening", new Pose(Normal, Bob: -3, EyeScale: 1.15, Extra: dc => SoundRings(dc, 1))),
            ("thinking", new Pose(Normal, LookX: 4, LookY: -5, Extra: dc => ThinkingDots(dc, 1))),
            ("speaking", new Pose(Normal, Bob: -2, Mouth: 3, Happy: true)),
            ("sleeping", new Pose(Normal, Bob: 3, Squash: 0.04, ClosedEyes: true, Extra: dc => Zzz(dc, 1))),
            ("muted", new Pose(Muted, EyeOpen: 0.55)),
            ("offline", new Pose(Offline, EyeOpen: 0.6, SadBrows: true, Extra: dc => Cloud(dc, 0))),
        };
        var rows = new (Color Back, Color Text)[] { (Rgb("#0D131D"), Rgb("#C6D3E1")), (Rgb("#F4F8FA"), Rgb("#3A4A5E")) };
        const int RowHeight = Frame + 30;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            for (int r = 0; r < rows.Length; r++)
            {
                dc.PushTransform(new TranslateTransform(0, r * RowHeight));
                dc.DrawRectangle(new SolidColorBrush(rows[r].Back), null, new Rect(0, 0, Frame * states.Length, RowHeight));
                for (int i = 0; i < states.Length; i++)
                {
                    dc.PushTransform(new TranslateTransform(i * Frame, 0));
                    DrawBuddy(dc, states[i].Pose);
                    var text = new FormattedText(states[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 15, new SolidColorBrush(rows[r].Text), 1.0);
                    dc.DrawText(text, new Point((Frame - text.Width) / 2, Frame + 2));
                    dc.Pop();
                }
                dc.Pop();
            }
        }
        var bmp = new RenderTargetBitmap(Frame * states.Length, RowHeight * rows.Length, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>Writes a PNG-compressed multi-resolution .ico (supported since Windows Vista).</summary>
    private static void WriteIcon(string path, Pose pose)
    {
        int[] sizes = [16, 24, 32, 48, 64, 256];
        var images = sizes.Select(s => RenderPng(pose, s)).ToList();
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(images[i].Length);
            w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }

    private static byte[] RenderPng(Pose pose, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 170.0, size / 170.0));
            dc.PushTransform(new TranslateTransform(-11, -10)); // crop to the helmet for small icons
            DrawBuddy(dc, pose);
            dc.Pop();
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static string Inv(FormattableString s) => FormattableString.Invariant(s);

    private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
