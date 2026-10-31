using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Buddy.Core.Conversation;

namespace Buddy.App;

/// <summary>
/// Swaps pre-cut, frozen frames of the sprite strips on a modest timer. Frame rate depends on the state
/// (≈6 fps idle, ≈2 fps sleeping, 15 fps while speaking) and the timer stops entirely while hidden or locked.
/// The speaking mouth follows playback amplitude.
/// </summary>
internal sealed class SpriteAnimator
{
    private const int FrameSize = 192;
    private static readonly Dictionary<string, BitmapSource[]> Strips = new();

    private readonly Image _image;
    private readonly Func<float> _speechLevel;
    private readonly DispatcherTimer _timer;
    private readonly Random _random = new();
    private PetAnimation _animation = PetAnimation.Idle;
    private int _frame;
    private int _blinkFrame = -1;
    private DateTime _nextBlink = DateTime.UtcNow.AddSeconds(3);
    private bool _paused;

    public SpriteAnimator(Image image, Func<float> speechLevel)
    {
        _image = image;
        _speechLevel = speechLevel;
        _timer = new DispatcherTimer(DispatcherPriority.Render);
        _timer.Tick += (_, _) => Tick();
        UpdateInterval();
        _timer.Start();
    }

    public void SetAnimation(PetAnimation animation)
    {
        if (animation == _animation && _image.Source is not null) return;
        _animation = animation;
        _frame = 0;
        _blinkFrame = -1;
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
        _timer.Interval = TimeSpan.FromMilliseconds(_blinkFrame >= 0 ? 60 : _animation switch
        {
            PetAnimation.Speaking => 66,
            PetAnimation.Listening => 130,
            PetAnimation.Waiting => 150,
            PetAnimation.Sleeping => 500,
            PetAnimation.Muted or PetAnimation.Offline => 700,
            _ => 170,
        });
    }

    private void Tick()
    {
        if (_animation == PetAnimation.Idle)
        {
            if (_blinkFrame >= 0)
            {
                if (++_blinkFrame >= 3)
                {
                    _blinkFrame = -1;
                    _nextBlink = DateTime.UtcNow.AddSeconds(2.5 + _random.NextDouble() * 4);
                    UpdateInterval();
                }
            }
            else if (DateTime.UtcNow >= _nextBlink)
            {
                _blinkFrame = 0;
                UpdateInterval();
            }
        }
        _frame++;
        Render();
    }

    private void Render()
    {
        BitmapSource frame;
        if (_animation == PetAnimation.Idle && _blinkFrame >= 0) frame = Get("blink")[_blinkFrame];
        else if (_animation == PetAnimation.Speaking)
        {
            float level = _speechLevel();
            int mouth = level < 0.04f ? 0 : level < 0.18f ? 1 : level < 0.42f ? 2 : 3;
            frame = Get("speak")[mouth];
        }
        else
        {
            var strip = Get(_animation switch
            {
                PetAnimation.Listening => "listen",
                PetAnimation.Waiting => "wait",
                PetAnimation.Sleeping => "sleep",
                PetAnimation.Muted => "muted",
                PetAnimation.Offline => "offline",
                _ => "idle",
            });
            frame = strip[_frame % strip.Length];
        }
        if (!ReferenceEquals(_image.Source, frame)) _image.Source = frame;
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
