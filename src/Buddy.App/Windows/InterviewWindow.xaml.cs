using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Buddy.App.Interop;
using Buddy.Core.Common;
using Buddy.Core.Conversation;

namespace Buddy.App.Windows;

public partial class InterviewWindow : Window
{
    private enum Turn { None, Opening, Answer, Feedback }

    private static readonly TimeSpan SessionLength = TimeSpan.FromMinutes(15);
    private readonly AppHost _host;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;
    private ConversationController? _controller;
    private PetStatus? _status;
    private Action<Caption>? _captionHandler;
    private Action<PetStatus>? _statusHandler;
    private Action<string>? _noticeHandler;
    private Turn _turn;
    private bool _locked, _closed, _changingSession, _hasQuestion, _micRequested, _typing;
    private bool _expired, _finished, _closingConnection, _automaticFeedbackRequested;
    private string _lastQuestion = "";
    private string? _notice, _typedDraft;

    internal InterviewWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ThemeManager.Attach(this);
        TargetRole.MaxLength = MockInterview.RoleLimit;
        JobBox.MaxLength = MockInterview.JobDescriptionLimit;
        FormatBox.ItemsSource = Enum.GetValues<InterviewFormat>();
        FormatBox.SelectedItem = InterviewFormat.Mixed;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateClock();
        StartButton.Click += async (_, _) => await StartAsync();
        ResetButton.Click += async (_, _) => await ResetAsync();
        SettingsButton.Click += (_, _) => _host.OpenSettings();
        SpeakButton.Click += (_, _) => ToggleMicrophone();
        SendButton.Click += (_, _) => SubmitText();
        AnswerModeButton.Click += (_, _) => ChangeAnswerMode();
        FeedbackButton.Click += (_, _) => Request(Turn.Feedback);
        RetryButton.Click += (_, _) => Request(Turn.Opening);
        AnswerBox.TextChanged += (_, _) => Render();
        OpacitySlider.ValueChanged += (_, _) => ApplyOpacity();
        TopBox.Checked += (_, _) => Topmost = true;
        TopBox.Unchecked += (_, _) => Topmost = false;
        Activated += (_, _) =>
        {
            if (_controller is null) RefreshNotesOption();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized || !_micRequested) return;
            RestorePreviousTurn("Voice answer cancelled when the window was minimized.");
            _controller?.CancelInterviewAnswer();
            Render();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            DisconnectHandlers();
        };
        Loaded += (_, _) => TargetRole.Focus();
        RefreshNotesOption();
        Render();
    }

    internal void SetWindowsLocked(bool locked)
    {
        _locked = locked;
        if (locked && _turn != Turn.None) RestorePreviousTurn("Windows locked during the turn. You can retry it.");
        if (!locked) RequestTimedFeedback();
        Render();
    }

    private void ApplyOpacity()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        // Composite the visible window and keep its standard Windows title bar and resize controls.
        var style = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64();
        if ((style & Native.WS_EX_LAYERED) == 0)
            Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_LAYERED));

        var alpha = (byte)Math.Round(OpacitySlider.Value * byte.MaxValue / 100);
        if (Native.SetLayeredWindowAttributes(handle, 0, alpha, Native.LWA_ALPHA)) return;
        OpacitySlider.IsEnabled = false;
        OpacitySlider.ToolTip = "Window opacity is unavailable in this Windows session.";
        Log.Warn("Mock interview window opacity could not be applied");
    }

    private async Task StartAsync()
    {
        if (_locked || _changingSession) return;
        if (string.IsNullOrWhiteSpace(TargetRole.Text))
        {
            StatusText.Text = "Enter a target role, such as Java developer.";
            TargetRole.Focus();
            return;
        }
        if (!_host.HasKey && !_host.Settings.SimulatedMode)
        {
            StatusText.Text = "Add a Gemini key in Settings or turn on Simulated mode.";
            return;
        }

        var role = TargetRole.Text.Trim();
        var format = (InterviewFormat)(FormatBox.SelectedItem ?? InterviewFormat.Mixed);
        var interview = new MockInterview(role, format, JobBox.Text);
        _changingSession = true;
        Render();
        try
        {
            var controller = await _host.StartPracticeAsync(this, interview, NotesBox.IsChecked == true);
            if (_closed || controller is null) return;
            ConnectHandlers(controller);
            _status = controller.Status;
            _typing = _status.MicMuted;
            RoleSummary.Text = $"{role} · {format}";
            PracticePanel.Visibility = Visibility.Visible;
            SetupPanel.Visibility = Visibility.Collapsed;
            Request(Turn.Opening);
        }
        catch (Exception ex)
        {
            Log.Error("Mock interview could not start", ex);
            DisconnectHandlers();
            await _host.EndPracticeAsync();
            _notice = "The practice session could not start. Try again.";
            PracticePanel.Visibility = Visibility.Collapsed;
            SetupPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            _changingSession = false;
            Render();
        }
    }

    private void ConnectHandlers(ConversationController controller)
    {
        _controller = controller;
        _captionHandler = caption => Dispatch(controller, () => ApplyCaption(caption));
        _statusHandler = status => Dispatch(controller, () => ApplyStatus(status));
        _noticeHandler = notice => Dispatch(controller, () =>
        {
            _notice = notice;
            if (controller.Status.Activity == ActivityState.Idle && _turn != Turn.None)
                RestorePreviousTurn(notice);
            Render();
        });
        controller.CaptionReceived += _captionHandler;
        controller.StatusChanged += _statusHandler;
        controller.Notice += _noticeHandler;
    }

    private void Dispatch(ConversationController controller, Action work) => Dispatcher.BeginInvoke(() =>
    {
        if (_controller == controller && !_closed) work();
    });

    private void DisconnectHandlers()
    {
        if (_controller is not { } controller) return;
        _controller = null;
        controller.CaptionReceived -= _captionHandler;
        controller.StatusChanged -= _statusHandler;
        controller.Notice -= _noticeHandler;
    }

    private bool CanRequest => !_locked && !_finished && _turn == Turn.None &&
        _status is { Activity: ActivityState.Idle, Connection: not (ConnectionState.Connecting or ConnectionState.Reconnecting) };

    private bool CanAnswer => _hasQuestion && !_expired && CanRequest;

    private void Request(Turn turn)
    {
        if (_controller is not { } controller || !CanRequest) return;
        _notice = null;
        _turn = turn;
        PromptBox.Clear();
        LastAnswer.Text = "";
        if (turn == Turn.Opening) controller.RequestInterviewQuestion();
        else
        {
            PromptHeading.Text = "Feedback";
            controller.RequestInterviewDebrief();
        }
        Render();
    }

    private void ChangeAnswerMode()
    {
        if (!CanAnswer || (_typing && _status?.MicMuted == true)) return;
        _typing = !_typing;
        Render();
        if (_typing) AnswerBox.Focus();
        else SpeakButton.Focus();
    }

    private void SubmitText()
    {
        if (!CanAnswer || _controller is not { } controller || string.IsNullOrWhiteSpace(AnswerBox.Text)) return;
        _notice = null;
        _typedDraft = AnswerBox.Text.Trim();
        _turn = Turn.Answer;
        controller.SendText(_typedDraft);
        AnswerBox.Clear();
        Render();
    }

    private void ToggleMicrophone()
    {
        if (_controller is not { } controller) return;
        if (_micRequested)
        {
            _micRequested = false;
            controller.PushToTalkUp();
        }
        else if (CanAnswer && _status?.MicMuted == false)
        {
            _notice = null;
            _micRequested = true;
            _turn = Turn.Answer;
            LastAnswer.Text = "";
            controller.PushToTalkDown();
        }
        Render();
    }

    private void ApplyCaption(Caption caption)
    {
        if (_turn == Turn.None) return;
        if (caption.Role == "user")
        {
            LastAnswer.Text = "You: " + caption.Text.Trim();
            return;
        }

        PromptBox.Text = caption.Text.Trim();
        if (!caption.Final) return;
        if (_turn != Turn.Feedback) _lastQuestion = PromptBox.Text;
        if (_turn == Turn.Opening)
        {
            _hasQuestion = true;
            ClockText.Visibility = Visibility.Visible;
            _clock.Restart();
            _timer.Start();
            UpdateClock();
        }
        else if (_turn == Turn.Feedback)
        {
            _finished = true;
            _clock.Stop();
            _timer.Stop();
            ClockText.Visibility = Visibility.Collapsed;
            CloseCompletedConnection();
        }
        _turn = Turn.None;
        _typedDraft = null;
        Render();
    }

    private void ApplyStatus(PetStatus status)
    {
        _status = status;
        _micRequested &= status.Activity == ActivityState.Listening;
        if (status.Activity == ActivityState.Idle)
        {
            if (_finished) CloseCompletedConnection();
            else if (_turn != Turn.None && _notice is not null) RestorePreviousTurn(_notice);
        }
        RequestTimedFeedback();
        Render();
    }

    private void CloseCompletedConnection()
    {
        if (_closingConnection || _status?.Activity != ActivityState.Idle) return;
        _closingConnection = true;
        _controller?.EndSession();
    }

    private void RestorePreviousTurn(string notice)
    {
        _notice = notice;
        _turn = Turn.None;
        _micRequested = false;
        PromptHeading.Text = "Question";
        PromptBox.Text = _lastQuestion;
        if (_typedDraft is { } draft) AnswerBox.Text = draft;
        _typedDraft = null;
    }

    private void UpdateClock()
    {
        var remaining = SessionLength - _clock.Elapsed;
        if (remaining > TimeSpan.Zero)
        {
            ClockText.Text = remaining.ToString(@"mm\:ss");
            return;
        }

        _expired = true;
        _timer.Stop();
        ClockText.Text = "00:00";
        RequestTimedFeedback();
        Render();
    }

    private void RequestTimedFeedback()
    {
        if (!_expired || !_hasQuestion || !CanRequest || _automaticFeedbackRequested) return;
        _automaticFeedbackRequested = true;
        Request(Turn.Feedback);
    }

    private void Render()
    {
        if (_closed) return;
        StartButton.IsEnabled = !_locked && !_changingSession;
        if (_controller is null)
        {
            StatusText.Text = _locked ? "Practice is paused while Windows is locked." :
                _notice ?? (_changingSession ? "Opening practice…" : "");
            return;
        }

        var label = _status?.Simulated == true ? "Simulated · " : "";
        StatusText.Text = label + (_locked ? "Practice is paused while Windows is locked." : _notice ??
            (_finished ? "Feedback ready." :
             _micRequested ? "Microphone on. Five seconds of silence submits your answer." :
             _turn == Turn.Feedback ? "Preparing feedback…" :
             _turn != Turn.None ? "Waiting for the interviewer…" :
             _status?.Activity == ActivityState.Speaking ? "The interviewer is speaking." :
             _expired ? "Time is up. Finish to get feedback." :
             _hasQuestion ? (_typing ? "Type your answer." : "Speak your answer when ready.") :
             "Retry the first question to begin."));

        bool answering = _hasQuestion && !_finished;
        SpeakButton.Visibility = answering && !_typing ? Visibility.Visible : Visibility.Collapsed;
        AnswerPanel.Visibility = answering && _typing ? Visibility.Visible : Visibility.Collapsed;
        AnswerModeButton.Visibility = answering && _status?.MicMuted == false ? Visibility.Visible : Visibility.Collapsed;
        FeedbackButton.Visibility = answering ? Visibility.Visible : Visibility.Collapsed;
        AnswerModeButton.Content = _typing ? "Use microphone" : "Type answer";
        AnswerModeButton.IsEnabled = CanAnswer;
        SpeakButton.Content = _micRequested ? "Finish answer now" : "Start speaking";
        SpeakButton.IsEnabled = !_locked && (_micRequested || (CanAnswer && _status?.MicMuted == false));
        SpeakButton.ToolTip = _status?.MicMuted == true ? "Unmute the microphone in Buddy settings, then start a new practice." : null;
        AnswerBox.IsEnabled = CanAnswer;
        SendButton.IsEnabled = CanAnswer && !string.IsNullOrWhiteSpace(AnswerBox.Text);
        FeedbackButton.IsEnabled = _hasQuestion && CanRequest;
        RetryButton.Visibility = !_hasQuestion && CanRequest ? Visibility.Visible : Visibility.Collapsed;
        var resetStyle = (Style)FindResource(_finished ? "InterviewAccentButton" : "QuietAction");
        if (ResetButton.Style != resetStyle) ResetButton.Style = resetStyle;
        ResetButton.IsEnabled = !_changingSession && _turn == Turn.None;
    }

    private async Task ResetAsync()
    {
        if (_changingSession) return;
        _changingSession = true;
        ResetButton.IsEnabled = false;
        DisconnectHandlers();
        _timer.Stop();
        _clock.Reset();
        await _host.EndPracticeAsync();
        if (_closed) return;

        _status = null;
        _turn = Turn.None;
        _typing = false;
        _hasQuestion = _expired = _finished = _closingConnection = _automaticFeedbackRequested = false;
        _lastQuestion = "";
        _notice = _typedDraft = null;
        AnswerBox.Clear();
        PromptBox.Clear();
        LastAnswer.Text = "";
        PromptHeading.Text = "Question";
        RoleSummary.Text = "15-minute practice";
        ClockText.Visibility = Visibility.Collapsed;
        PracticePanel.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Visible;
        _changingSession = false;
        RefreshNotesOption();
        Render();
        TargetRole.Focus();
    }

    private void RefreshNotesOption()
    {
        NotesBox.IsEnabled = !string.IsNullOrEmpty(_host.Settings.KnowledgeFolder);
        if (!NotesBox.IsEnabled) NotesBox.IsChecked = false;
    }
}
