using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Buddy.App.Windows;
using Buddy.Core.Conversation;
using Buddy.Core.Desktop;
using Buddy.Core.Memory;

namespace Buddy.App;

/// <summary>
/// Developer preview (--render-ui &lt;dir&gt;): renders Buddy's own windows off-screen to PNG in light and dark themes
/// with sample data, so the design can be reviewed without capturing the user's screen. Use a throwaway
/// BUDDY_DATA_DIR: it writes sample memories.
/// </summary>
internal static class UiPreview
{
    public static async Task RunAsync(AppHost host, string dir)
    {
        Directory.CreateDirectory(dir);
        host.Memory?.SaveFromUi(Subjects.User, ProfileKeys.Name, "Alex");
        host.Memory?.SaveFromUi(Subjects.User, ProfileKeys.PreferredName, "Al");
        host.Memory?.SaveFromUi(Subjects.User, "hometown", "Pune");
        host.Memory?.SaveFromUi(Subjects.User, "interest", "chess");

        foreach (bool dark in new[] { false, true })
        {
            ThemeManager.ForceForPreview(dark);
            string t = dark ? "dark" : "light";

            var settings = new SettingsWindow(host);
            foreach (var page in new[] { "General", "Conversation", "Screen", "Knowledge", "Memory", "Appearance" })
            {
                settings.ShowPage(page);
                await Render(settings, Path.Combine(dir, $"settings-{page.ToLowerInvariant()}-{t}.png"));
            }
            settings.Close();

            var chat = new ChatWindow(host);
            chat.AddCaption(new Caption("user", "Hi Buddy! What's on my screen?", true));
            chat.AddCaption(new Caption("assistant", "That's your shopping list — milk, eggs and coffee. Want me to remember it?", true));
            chat.AddCaption(new Caption("user", "Call me Al from now on.", true));
            chat.AddCaption(new Caption("assistant", "Got it, Al! I'll call you that.", true));
            await Render(chat, Path.Combine(dir, $"chat-{t}.png"));
            chat.Close();

            var memory = new MemoryWindow(host);
            await Render(memory, Path.Combine(dir, $"memory-{t}.png"));
            memory.Close();

            var picker = ScreenPickerWindow.CreatePreview();
            await Render(picker, Path.Combine(dir, $"picker-{t}.png"));
            picker.Close();

            await host.PetPreviewAsync(Path.Combine(dir, $"pet-{t}.png"), Path.Combine(dir, $"ring-{t}.png"));
        }
        ThemeManager.Apply();
    }

    public static async Task Render(Window window, string path)
    {
        if (!window.IsVisible)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = -32000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Show();
        }
        await Task.Delay(350);
        window.UpdateLayout();
        RenderElement((FrameworkElement)window.Content, window.Background, path);
    }

    public static void RenderElement(FrameworkElement element, Brush? background, string path)
    {
        var size = new Size(Math.Max(1, element.ActualWidth), Math.Max(1, element.ActualHeight));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (background is not null) dc.DrawRectangle(background, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(element), null, new Rect(size));
        }
        var bmp = new RenderTargetBitmap((int)(size.Width * 1.25), (int)(size.Height * 1.25), 120, 120, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
