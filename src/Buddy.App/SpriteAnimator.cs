using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Buddy.Core.Conversation;
using Buddy.Core.Desktop;

namespace Buddy.App;

/// <summary>
/// Swaps pre-cut, frozen frames of the sprite strips on a modest timer. Frame rate depends on the state
/// (≈6 fps idle, ≈2 fps sleeping, 15 fps while speaking) and the timer stops entirely while hidden, collapsed or
/// locked. Awake strips have no eyes; <see cref="PoseChanged"/> tells the live eye overlay where to draw them
/// (null = this state has eyes baked in, e.g. sleeping or offline).
/// </summary>
internal sealed class SpriteAnimator
{
    private const int FrameSize = BuddyRig.FrameSize;
    private static readonly Dictionary<string, BitmapSource[]> Strips = new();

    private readonly Image _image;
    private readonly Func<float> _speechLevel;
    private readonly DispatcherTimer _timer;
    private PetAnimation _animation = PetAnimation.Idle;
    private int _frame;
    private bool _paused;

    public SpriteAnimator(Image image, Func<float> speechLevel)
    {
        _image = image;
        _speechLevel = speechLevel;
        _timer = new DispatcherTimer(DispatcherPriority.Render);
        _timer.Tick += (_, _) => { _frame++; Render(); };
        UpdateInterval();
        _timer.Start();
    }

    public event Action<EyePose?>? PoseChanged;

    public PetAnimation Animation => _animation;

    public void SetAnimation(PetAnimation animation)
    {
        if (animation == _animation && _image.Source is not null) return;
        _animation = animation;
        _frame = 0;
        UpdateInterval();
        Render();
    }

    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (paused) _timer.Stop();
        else { UpdateInterval(); _timer.Start(); Render(); }
    }

    private void UpdateInterval()
    {
        _timer.Interval = TimeSpan.FromMilliseconds(_animation switch
        {
            PetAnimation.Speaking => 66,
            PetAnimation.Listening => 130,
            PetAnimation.Waiting => 150,
            PetAnimation.Sleeping => 500,
            PetAnimation.Muted or PetAnimation.Offline => 700,
            _ => 170,
        });
    }

    private void Render()
    {
        (string strip, int index, EyePose? pose) = _animation switch
        {
            PetAnimation.Speaking => SpeakFrame(),
            PetAnimation.Listening => ("listen", _frame % BuddyRig.ListenFrames, BuddyRig.Listen(_frame % BuddyRig.ListenFrames)),
            PetAnimation.Waiting => ("wait", _frame % BuddyRig.WaitFrames, BuddyRig.Wait(_frame % BuddyRig.WaitFrames)),
            PetAnimation.Muted => ("muted", _frame % BuddyRig.MutedFrames, BuddyRig.Muted(_frame % BuddyRig.MutedFrames)),
            PetAnimation.Sleeping => ("sleep", _frame % 4, (EyePose?)null),
            PetAnimation.Offline => ("offline", _frame % 2, (EyePose?)null),
            _ => ("idle", _frame % BuddyRig.IdleFrames, BuddyRig.Idle(_frame % BuddyRig.IdleFrames)),
        };
        var frame = Get(strip)[index];
        if (!ReferenceEquals(_image.Source, frame)) _image.Source = frame;
        PoseChanged?.Invoke(pose);
    }

    private (string, int, EyePose?) SpeakFrame()
    {
        float level = _speechLevel();
        int mouth = level < 0.04f ? 0 : level < 0.18f ? 1 : level < 0.42f ? 2 : 3;
        return ("speak", mouth, BuddyRig.Speak(mouth));
    }

    private static BitmapSource[] Get(string name)
    {
        if (Strips.TryGetValue(name, out var frames)) return frames;
        var sheet = new BitmapImage();
        sheet.BeginInit();
        sheet.UriSource = new Uri($"pack://application:,,,/Assets/sprites/{name}.png");
        sheet.CacheOption = BitmapCacheOption.OnLoad;
        sheet.EndInit();
        sheet.Freeze();
        int count = sheet.PixelWidth / FrameSize;
        frames = new BitmapSource[count];
        for (int i = 0; i < count; i++)
        {
            var crop = new CroppedBitmap(sheet, new System.Windows.Int32Rect(i * FrameSize, 0, FrameSize, FrameSize));
            crop.Freeze();
            frames[i] = crop;
        }
        Strips[name] = frames;
        return frames;
    }
}

/// <summary>
/// Moves the eyes toward the mouse when it is within ~300 DIP of Buddy, glances around on its own otherwise, and
/// blinks every few seconds, and smiles while the mouse is on him. Polls the cursor 4×/s while it is far and ~30×/s while it is near; stops completely
/// while Buddy is asleep, offline, hidden or shrunk to a dot.
/// </summary>
internal sealed class EyeTracker
{
    private const double RangeDip = 300;
    private static readonly TimeSpan NearInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan FarInterval = TimeSpan.FromMilliseconds(250);

    private readonly EyesView _eyes;
    private readonly DispatcherTimer _timer;
    private readonly Random _random = new();
    private Vector _target;
    private DateTime _nextGlance = DateTime.UtcNow.AddSeconds(2);
    private DateTime _nextBlink = DateTime.UtcNow.AddSeconds(3);
    private int _blinkStep = -1;
    private bool _active;

    public EyeTracker(EyesView eyes)
    {
        _eyes = eyes;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FarInterval };
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Starts or stops tracking (only while awake eyes are visible).</summary>
    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active) _timer.Start();
        else
        {
            _timer.Stop();
            _blinkStep = -1;
            _eyes.Openness = 1;
            _eyes.Petted = false;
        }
    }

    private void Tick()
    {
        bool near = false;
        if (Interop.Native.GetCursorPos(out var p) && PresentationSource.FromVisual(_eyes) is { } source)
        {
            double dpi = source.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var mid = _eyes.PointToScreen(new Point(_eyes.ActualWidth / 2, _eyes.ActualHeight * 0.59));
            var toCursor = new Vector(p.X - mid.X, p.Y - mid.Y);
            near = toCursor.Length <= RangeDip * dpi;
            // On-screen width of the sprite (includes the size setting); the helmet's radius is about 0.3 of it.
            double width = _eyes.PointToScreen(new Point(_eyes.ActualWidth, 0)).X - _eyes.PointToScreen(new Point(0, 0)).X;
            _eyes.Petted = toCursor.Length <= width * 0.3;
            if (near)
            {
                // Direction from Buddy's face to the cursor; full deflection once the cursor is ~60 px away.
                var dir = toCursor;
                double strength = Math.Min(1.0, dir.Length / (60 * dpi));
                if (dir.Length > 0.001) dir.Normalize();
                _target = dir * Buddy.Core.Desktop.BuddyRig.MaxLook * strength;
            }
        }
        else
        {
            _eyes.Petted = false;
        }
        var posed = new Vector(_eyes.Pose.LookX, _eyes.Pose.LookY);
        if (!near && posed.Length > 0)
        {
            _target = posed; // e.g. thinking: eyes up and to the side (clamped by EyesView)
        }
        else if (!near && DateTime.UtcNow >= _nextGlance)
        {
            // Looking around on his own: mostly straight ahead, sometimes a glance to the side.
            _target = _random.NextDouble() < 0.45
                ? new Vector(0, 0)
                : new Vector((_random.NextDouble() * 2 - 1) * Buddy.Core.Desktop.BuddyRig.MaxLook, (_random.NextDouble() * 1.4 - 0.7) * Buddy.Core.Desktop.BuddyRig.MaxLook);
            _nextGlance = DateTime.UtcNow.AddSeconds(1.5 + _random.NextDouble() * 3.5);
        }

        var look = _eyes.Look;
        _eyes.Look = look + (_target - look) * (near ? 0.35 : 0.5);

        // Blink: 1 → 0.1 → 1 over three quick steps.
        if (_blinkStep < 0 && DateTime.UtcNow >= _nextBlink) _blinkStep = 0;
        if (_blinkStep >= 0)
        {
            _eyes.Openness = _blinkStep switch { 0 => 0.45, 1 => 0.1, 2 => 0.5, _ => 1 };
            if (++_blinkStep > 3)
            {
                _blinkStep = -1;
                _nextBlink = DateTime.UtcNow.AddSeconds(2.5 + _random.NextDouble() * 4);
            }
        }

        var interval = near || _blinkStep >= 0 || (_target - _eyes.Look).Length > 0.05 ? NearInterval : FarInterval;
        if (_timer.Interval != interval) _timer.Interval = interval;
    }
}
