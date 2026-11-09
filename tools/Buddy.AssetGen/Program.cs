using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Buddy.AssetGen;

/// <summary>
/// Generates Buddy's TEMPORARY sprite strips (original vector drawing, no third-party art) and the app icon.
/// Each strip is one animation; frames are laid out horizontally at <see cref="Frame"/> px.
/// </summary>
internal static class Program
{
    private const int Frame = 192;

    private sealed record Palette(Color Light, Color Mid, Color Edge, Color Glow, Color Eye, Color Cheek);

    private static readonly Palette Normal = new(Rgb("#C9FFF3"), Rgb("#63E4C9"), Rgb("#239E8A"), Rgb("#7AF5DC"), Rgb("#1F2B40"), Rgb("#FF8FA3"));
    private static readonly Palette Muted = new(Rgb("#DDEFEA"), Rgb("#9CC9BF"), Rgb("#5E8C83"), Rgb("#A9D9CF"), Rgb("#2A3547"), Rgb("#E2A4AF"));
    private static readonly Palette Offline = new(Rgb("#E3E8EE"), Rgb("#A9B4C0"), Rgb("#66717E"), Rgb("#B9C3CE"), Rgb("#2E3542"), Rgb("#C9A0A8"));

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
        bool NoEyes = false);

    private static Pose FromRig(Palette c, Buddy.Core.Desktop.EyePose e, double squash = 0, int mouth = 0, Action<DrawingContext>? extra = null) =>
        new(c, Bob: e.Bob, Squash: squash, EyeOpen: e.Open, EyeScale: e.Scale, LookX: e.LookX, LookY: e.LookY, Mouth: mouth, Extra: extra, NoEyes: true);

    [STAThread]
    private static int Main(string[] args)
    {
        var outDir = args.Length > 0 ? args[0] : Path.Combine("src", "Buddy.App", "Assets");
        var spriteDir = Path.Combine(outDir, "sprites");
        Directory.CreateDirectory(spriteDir);

        // Awake states are drawn WITHOUT eyes: the app draws live eyes that follow the cursor (see BuddyRig).
        Save(spriteDir, "idle", Enumerable.Range(0, Buddy.Core.Desktop.BuddyRig.IdleFrames).Select(i => FromRig(Normal, Buddy.Core.Desktop.BuddyRig.Idle(i), Buddy.Core.Desktop.BuddyRig.IdleSquash(i))));
        Save(spriteDir, "listen", Enumerable.Range(0, Buddy.Core.Desktop.BuddyRig.ListenFrames).Select(i => FromRig(Normal, Buddy.Core.Desktop.BuddyRig.Listen(i), extra: dc => SoundRings(dc, i))));
        Save(spriteDir, "wait", Enumerable.Range(0, Buddy.Core.Desktop.BuddyRig.WaitFrames).Select(i => FromRig(Normal, Buddy.Core.Desktop.BuddyRig.Wait(i), extra: dc => ThinkingDots(dc, i))));
        Save(spriteDir, "speak", Enumerable.Range(0, Buddy.Core.Desktop.BuddyRig.SpeakFrames).Select(i => FromRig(Normal, Buddy.Core.Desktop.BuddyRig.Speak(i), Buddy.Core.Desktop.BuddyRig.SpeakSquash(i), mouth: i)));
        Save(spriteDir, "muted", Enumerable.Range(0, Buddy.Core.Desktop.BuddyRig.MutedFrames).Select(i => FromRig(Muted, Buddy.Core.Desktop.BuddyRig.Muted(i))));
        Save(spriteDir, "sleep", Enumerable.Range(0, 4).Select(i => new Pose(Normal, Bob: 3 + Math.Sin(i / 4.0 * 2 * Math.PI) * 2, Squash: 0.04, ClosedEyes: true, Extra: dc => Zzz(dc, i))));
        var blink = Path.Combine(spriteDir, "blink.png");
        if (File.Exists(blink)) File.Delete(blink); // blinking is now done by the live eyes
        Save(spriteDir, "offline", Enumerable.Range(0, 2).Select(i => new Pose(Offline, Bob: i * 1.0, EyeOpen: 0.6, SadBrows: true, Extra: dc => Cloud(dc, i))));

        WriteIcon(Path.Combine(outDir, "buddy.ico"), new Pose(Normal));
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
                DrawBuddy(dc, list[i]);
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
        double cx = 96, cy = 112 + p.Bob;
        double rx = 60 * (1 + p.Squash), ry = 56 * (1 - p.Squash);
        var c = p.Colors;

        // Soft outer glow.
        var glow = new RadialGradientBrush(Color.FromArgb(110, c.Glow.R, c.Glow.G, c.Glow.B), Color.FromArgb(0, c.Glow.R, c.Glow.G, c.Glow.B));
        dc.DrawEllipse(glow, null, new Point(cx, cy), rx + 22, ry + 22);

        // Ground shadow.
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), null, new Point(96, 178), 44 - p.Bob, 6);

        // Wisp tuft on top.
        var tuft = Geometry.Parse(FormattableString.Invariant($"M {cx - 8},{cy - ry + 6} C {cx - 14},{cy - ry - 18} {cx + 4},{cy - ry - 30} {cx + 14},{cy - ry - 34} C {cx + 6},{cy - ry - 20} {cx + 14},{cy - ry - 8} {cx + 8},{cy - ry + 6} Z"));
        dc.DrawGeometry(new LinearGradientBrush(c.Light, c.Mid, 90), null, tuft);

        // Body.
        var body = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.35, 0.3),
            Center = new Point(0.45, 0.42),
            RadiusX = 0.75,
            RadiusY = 0.75,
            GradientStops = { new GradientStop(c.Light, 0), new GradientStop(c.Mid, 0.55), new GradientStop(c.Edge, 1) },
        };
        dc.DrawEllipse(body, new Pen(new SolidColorBrush(Color.FromArgb(90, c.Edge.R, c.Edge.G, c.Edge.B)), 1.5), new Point(cx, cy), rx, ry);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), null, new Point(cx - 24, cy - 30), 14, 9);

        // Cheeks.
        var cheek = new SolidColorBrush(Color.FromArgb(110, c.Cheek.R, c.Cheek.G, c.Cheek.B));
        dc.DrawEllipse(cheek, null, new Point(cx - 36, cy + 12), 9, 5.5);
        dc.DrawEllipse(cheek, null, new Point(cx + 36, cy + 12), 9, 5.5);

        // Eyes (skipped for awake frames: the app draws live eyes that follow the cursor).
        var eyeBrush = new SolidColorBrush(c.Eye);
        foreach (var ex in new[] { cx - 22, cx + 22 })
        {
            double ey = cy - 6;
            if (p.ClosedEyes)
            {
                var arc = Geometry.Parse(FormattableString.Invariant($"M {ex - 9},{ey} Q {ex},{ey + 7} {ex + 9},{ey}"));
                dc.DrawGeometry(null, new Pen(eyeBrush, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
                continue;
            }
            if (!p.NoEyes) DrawEye(dc, c.Eye, ex, ey, p.EyeScale, p.EyeOpen, p.LookX * 0.6, p.LookY * 0.6);
            if (p.SadBrows)
            {
                double dir = ex < cx ? 1 : -1;
                dc.DrawLine(new Pen(eyeBrush, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                    new Point(ex - 8 * dir, ey - 15), new Point(ex + 6 * dir, ey - 19));
            }
        }

        // Mouth: 0 = gentle smile, 1..3 = open (speech amplitude).
        double my = cy + 16;
        if (p.Mouth == 0)
        {
            var smile = Geometry.Parse(FormattableString.Invariant($"M {cx - 8},{my} Q {cx},{my + (p.SadBrows ? -3 : 6)} {cx + 8},{my}"));
            dc.DrawGeometry(null, new Pen(eyeBrush, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, smile);
        }
        else
        {
            double open = 3 + p.Mouth * 4.2, width = 7 + p.Mouth * 1.8;
            dc.DrawEllipse(new SolidColorBrush(Rgb("#5A2636")), null, new Point(cx, my + open * 0.4), width, open);
            dc.DrawEllipse(new SolidColorBrush(Rgb("#FF7D93")), null, new Point(cx, my + open * 0.9), width * 0.55, open * 0.38);
        }

        p.Extra?.Invoke(dc);
    }

    /// <summary>White eye with a dark pupil (same look as the app's live eyes in EyesView).</summary>
    internal static void DrawEye(DrawingContext dc, Color pupil, double ex, double ey, double scale, double open, double lookX, double lookY)
    {
        double sw = 9.5 * scale, sh = Math.Max(1.4, 12 * scale * open);
        var sclera = new EllipseGeometry(new Point(ex, ey), sw, sh);
        dc.DrawGeometry(Brushes.White, new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 40, 40)), 1), sclera);
        dc.PushClip(sclera);
        double pw = 6.6 * scale, ph = 8.6 * scale;
        var center = new Point(ex + lookX, ey + lookY * open);
        dc.DrawEllipse(new SolidColorBrush(pupil), null, center, pw, ph);
        dc.DrawEllipse(Brushes.White, null, new Point(center.X - 2.2 * scale, center.Y - 3.2 * scale), 2.3 * scale, 2.3 * scale);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), null, new Point(center.X + 2.4 * scale, center.Y + 2.8 * scale), 1.1 * scale, 1.1 * scale);
        dc.Pop();
    }

    private static void SoundRings(DrawingContext dc, int frame)
    {
        for (int k = 0; k < 2; k++)
        {
            double phase = (frame + k * 2) % 4 / 4.0;
            byte alpha = (byte)(200 * (1 - phase));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, 120, 230, 255)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double r = 70 + phase * 14;
            dc.DrawGeometry(null, pen, Arc(96, 110, r, 160, 200));
            dc.DrawGeometry(null, pen, Arc(96, 110, r, -20, 20));
        }
    }

    private static void ThinkingDots(DrawingContext dc, int frame)
    {
        for (int k = 0; k < 3; k++)
        {
            bool lit = frame % 3 == k;
            byte a = (byte)(lit ? 240 : 110);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(a, 255, 255, 255)), new Pen(new SolidColorBrush(Color.FromArgb(a, 35, 158, 138)), 1.5),
                new Point(124 + k * 15, 34 - (lit ? 4 : 0)), 5, 5);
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
                new SolidColorBrush(Color.FromArgb(a, 70, 110, 160)), 1.0);
            dc.DrawText(text, new Point(132 + t * 18, 46 - t * 26));
        }
    }

    private static void Cloud(DrawingContext dc, int frame)
    {
        var brush = new SolidColorBrush(Color.FromArgb(220, 230, 235, 242));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(220, 110, 120, 135)), 1.5);
        double y = 34 + frame;
        var g = new GeometryGroup();
        g.Children.Add(new EllipseGeometry(new Point(140, y), 12, 9));
        g.Children.Add(new EllipseGeometry(new Point(152, y - 6), 11, 10));
        g.Children.Add(new EllipseGeometry(new Point(163, y), 10, 8));
        dc.DrawGeometry(brush, pen, g);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(230, 200, 70, 80)), 2.5), new Point(138, y + 10), new Point(166, y - 14));
    }

    private static Geometry Arc(double cx, double cy, double r, double fromDeg, double toDeg)
    {
        Point P(double deg) => new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180));
        var fig = new PathFigure { StartPoint = P(fromDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(toDeg), new Size(r, r), 0, false, SweepDirection.Clockwise, true));
        return new PathGeometry([fig]);
    }

    /// <summary>Labelled preview of every state for the README.</summary>
    private static void WritePreview(string path)
    {
        var states = new (string Label, Pose Pose)[]
        {
            ("idle", new Pose(Normal)),
            ("listening", new Pose(Normal, Bob: -3, EyeScale: 1.15, Extra: dc => SoundRings(dc, 1))),
            ("thinking", new Pose(Normal, LookX: 4, LookY: -5, Extra: dc => ThinkingDots(dc, 1))),
            ("speaking", new Pose(Normal, Bob: -2, Mouth: 3)),
            ("sleeping", new Pose(Normal, Bob: 3, Squash: 0.04, ClosedEyes: true, Extra: dc => Zzz(dc, 1))),
            ("muted", new Pose(Muted, EyeOpen: 0.55)),
            ("offline", new Pose(Offline, EyeOpen: 0.6, SadBrows: true, Extra: dc => Cloud(dc, 0))),
        };
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Rgb("#F4F8FA")), null, new Rect(0, 0, Frame * states.Length, Frame + 30), 16, 16);
            for (int i = 0; i < states.Length; i++)
            {
                dc.PushTransform(new TranslateTransform(i * Frame, 0));
                DrawBuddy(dc, states[i].Pose);
                var text = new FormattedText(states[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 15, new SolidColorBrush(Rgb("#3A4A5E")), 1.0);
                dc.DrawText(text, new Point((Frame - text.Width) / 2, Frame + 2));
                dc.Pop();
            }
        }
        var bmp = new RenderTargetBitmap(Frame * states.Length, Frame + 30, 96, 96, PixelFormats.Pbgra32);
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
            dc.PushTransform(new ScaleTransform(size / 150.0, size / 150.0));
            dc.PushTransform(new TranslateTransform(-21, -30)); // crop to the body for small icons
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

    private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
