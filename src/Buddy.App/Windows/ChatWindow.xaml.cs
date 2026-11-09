using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using Buddy.Core.Conversation;

namespace Buddy.App.Windows;

/// <summary>Focusable window for typed input and a bounded caption log (last 60 messages, RAM only).</summary>
public partial class ChatWindow : Window
{
    private const int MaxLines = 60;
    private readonly AppHost _host;
    private readonly ObservableCollection<ChatLine> _lines = new();
    private ChatLine? _partialUser;
    private ChatLine? _partialPet;

    internal ChatWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ThemeManager.Attach(this);
        NameText.Text = _host.Settings.CompanionName;
        Lines.ItemsSource = _lines;
        SendButton.Click += (_, _) => Send();
        StopButton.Click += (_, _) => _host.Controller?.StopResponse();
        CopyAllButton.Click += (_, _) =>
        {
            var text = string.Join(Environment.NewLine + Environment.NewLine, _lines.Select(l => $"{l.Who}: {l.Text}"));
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); StatusText.Text = "Conversation copied to the clipboard."; }
            catch (System.Runtime.InteropServices.COMException) { StatusText.Text = "The clipboard is busy; try again."; }
        };
        Loaded += (_, _) => Input.Focus();
        if (_host.Controller is { } c) UpdateStatus(c.Status);
    }

    internal void ShowNear(Window pet)
    {
        if (!IsVisible)
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Clamp(pet.Left - Width - 8, area.Left, area.Right - Width);
            Top = Math.Clamp(pet.Top + pet.Height - Height, area.Top, area.Bottom - Height);
            Show();
        }
        Activate();
        Input.Focus();
    }

    private void Send()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Clear();
        _partialUser = null; // the controller echoes the typed text as a final user caption
        _host.Controller?.SendText(text);
    }

    public void AddCaption(Caption c)
    {
        bool user = c.Role == "user";
        ref var partial = ref user ? ref _partialUser : ref _partialPet;
        if (partial is null)
        {
            partial = new ChatLine(user ? "You" : _host.Settings.CompanionName, c.Text, user);
            _lines.Add(partial);
            while (_lines.Count > MaxLines) _lines.RemoveAt(0);
        }
        else partial.Text = c.Text;
        if (c.Final) partial = null;
        Scroller.ScrollToEnd();
    }

    public void UpdateStatus(PetStatus s) => StatusText.Text = PetStateDeriver.Describe(s);
}

public sealed class ChatLine(string who, string text, bool isUser) : INotifyPropertyChanged
{
    private string _text = text;
    public string Who { get; } = who;
    public bool IsUser { get; } = isUser;

    public string Text
    {
        get => _text;
        set { _text = value; OnChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
