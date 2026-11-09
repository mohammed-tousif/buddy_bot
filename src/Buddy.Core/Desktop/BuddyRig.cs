namespace Buddy.Core.Desktop;

/// <summary>Body/eye pose for one sprite frame, in sprite pixels (frames are <see cref="BuddyRig.FrameSize"/> square).</summary>
public readonly record struct EyePose(double Bob, double Scale, double Open, double LookX, double LookY);

/// <summary>
/// Single source of truth for Buddy's geometry, shared by the sprite generator (tools/Buddy.AssetGen) and the live eye
/// overlay in the app, so the vector eyes sit exactly where the body is drawn in every frame.
/// </summary>
public static class BuddyRig
{
    public const int FrameSize = 192;
    public const double CenterX = 96, BaseCenterY = 112;
    public const double EyeOffsetX = 22, EyeOffsetY = -6;
    public const double EyeHalfWidth = 8.5, EyeHalfHeight = 11;
    /// <summary>How far a pupil may travel from the eye centre when looking around (sprite px).</summary>
    public const double MaxLook = 3.6;
    public const double ScleraRx = 9.5, ScleraRy = 12, PupilRx = 6.6, PupilRy = 8.6;

    public const int IdleFrames = 6, ListenFrames = 4, WaitFrames = 6, SpeakFrames = 4, MutedFrames = 2;

    public static EyePose Idle(int i) => new(Math.Sin(i / 6.0 * 2 * Math.PI) * 4, 1, 1, 0, 0);
    public static double IdleSquash(int i) => Math.Sin(i / 6.0 * 2 * Math.PI) * 0.025;
    public static EyePose Listen(int i) => new(-3, 1.15, 1, 0, 0);
    public static EyePose Wait(int i) => new(Math.Sin(i / 6.0 * 2 * Math.PI) * 2, 1, 1, 4, -5);
    public static EyePose Speak(int mouth) => new(-mouth * 0.8, 1, 1, 0, 0);
    public static double SpeakSquash(int mouth) => -mouth * 0.01;
    public static EyePose Muted(int i) => new(i * 1.5, 1, 0.55, 0, 0);

    public static double EyeCenterY(EyePose p) => BaseCenterY + p.Bob + EyeOffsetY;
}
