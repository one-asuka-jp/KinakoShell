using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text;

namespace KinakoShell;

internal sealed partial class LivePanels
{
    static readonly Brush Light = Brushes.AliceBlue;
    readonly Window access = Panel(Ui.Get("KinakoShellCredentials"), 580, 520);
    readonly Window viewers = Panel(Ui.Get("KinakoShellViewers"), 1154, 580);

    readonly Window monitor = Panel(Ui.Get("KinakoShellLiveMonitor"), 940, 620);
    readonly TextBox key = Field();
    readonly TextBlock timeStatus = Label(Ui.Get("GettingEndTime"));
    readonly TextBlock timeNote = Label("");
    readonly TextBox remaining = new() { Width = 84, MaxLength = 4, Padding = new Thickness(6) };
    readonly Button applyTime = new() { Content = Ui.Get("SetTimeLeft") };
    public event Action<int>? TimeRequested;

    public void TimeResult(string message)
    {
        timeNote.Text = message;
        remaining.IsEnabled = applyTime.IsEnabled = true;
    }
    readonly TextBox output = Field();
    readonly TextBox annotated = Field();
    readonly CheckBox showMarks = Option(Ui.Get("ShowControls"), false);

    readonly CheckBox follow = Option(Ui.Get("FollowOutput"), true);
    readonly TextBlock update = Label(Ui.Get("WaitingForFirstUpdate"));
    readonly TextBlock mode = Label("");
    readonly TextBlock logState = Label(Ui.Get("LoggingOff"));
    public event Action<string,int>? MaskAudit;
    public void ShowLog(bool events, bool masked, bool raw)
    {
        if (!events && !masked) return;
        logState.Text = Ui.Get("Logging") + string.Join(" / ", new[] {
            masked ? Ui.Get("MaskedSharedScreen") : null, events ? Ui.Get("SessionEvents") : null,
            raw ? Ui.Get("IncludesRawOutput") : null }.Where(x => x != null));
        logState.Foreground = raw ? Brushes.LightPink : Brushes.LightSkyBlue;
    }
    public void LogError()
    {
        logState.Text = Ui.Get("LoggingFailedRecordingStopped");
        logState.Foreground = Brushes.LightPink;
    }
    readonly TextBlock stats = Label("");
    readonly Button toggle = new();
    readonly Button restoreDraft = new() { Content = Ui.Get("EditOriginal"), ToolTip = Ui.Get("ShowTheUnmaskedDraftLocally") };
    string? originalDraft;
    int draftCount;
    string? nextOriginal;
    int nextCount;
    readonly Button direct = new() { Content = Ui.Get("PublishAsIs") };
    readonly Button edit = new() { Content = Ui.Get("FreezeAndEdit") };
    readonly Button mask = new() { Content = Ui.Get("MaskAllMatches") };
    readonly Button publish = new() { Content = Ui.Get("PublishEdits") };
    public event Action? DraftDiscarded;
    readonly Button discard = new()
    {
        Content = Ui.Get("DiscardCapture"),
        ToolTip = Ui.Get("DiscardMonitorHistoryEditsAndPending")
    };
    readonly Button hold = new() { Content = Ui.Get("MakePrivate") };
    readonly Action clear;
    readonly Action<AccessMode> indicate;
    bool editing;
    bool pending = true;
    bool review;
    public bool Full => !review;
    readonly Button protect = new();
    public event Action<string>? Protect;
    string protection = "";
    public void SetProtection(string state)
    {
        if (review) return;
        protection = state;
        Refresh();
    }
    string? approved;
    string history = "";
    public int Version { get; private set; }
    string sessionId;
    string? previous;
    bool finished;

    static Window Panel(string title, int width, int height) => new()
    {
        Title = title, Width = width, Height = height, MinWidth = 420, MinHeight = 280,
        Background = new SolidColorBrush(Color.FromRgb(16,22,30)),
        Foreground = Light, FontFamily = new FontFamily("Yu Gothic UI"), FontSize = 14,
        ShowActivated = false
    };

    static TextBlock Label(string value) => new()
    {
        Text = value, Foreground = Light, Margin = new Thickness(0,5,0,6), TextWrapping = TextWrapping.Wrap
    };

    static CheckBox Option(string value, bool selected) => new()
    {
        Content = value, IsChecked = selected, Foreground = Light,
        Margin = new Thickness(0,8,16,8), VerticalAlignment = VerticalAlignment.Center
    };

    static TextBox Field() => new()
    {
        IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
        BorderThickness = new Thickness(1), Padding = new Thickness(8),
        FontFamily = new FontFamily("Consolas, MS Gothic"), FontSize = 15,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    static CheckBox Pin(Window window)
    {
        var pin = Option(Ui.Get("AlwaysOnTop"), false);
        pin.Checked += (_,_) => window.Topmost = true;
        pin.Unchecked += (_,_) => window.Topmost = false;
        return pin;
    }

    public LivePanels(string host, int readPort, int writePort, string id, bool local, Action stop, bool reviewMode, Action clearBuffer, Action<AccessMode> showMode, Func<LiveReceiver.Decision,Task<bool>> manage, bool encrypted = false)
    {
        sessionId = id;
        review = reviewMode;
        clear = clearBuffer;
        indicate = showMode;
        var details = new StackPanel { Margin = new Thickness(16) };
        var url = Field();
        url.Text = $"https://{host}:{readPort}/tail\r\nhttps://{host}:{readPort}/events";
        if (!encrypted)
        {
            details.Children.Add(Label(Ui.Get("GETOnDemandAndSSE")));
            details.Children.Add(url);
            if (!local) details.Children.Add(Label(Ui.Get("PublisherHTTPSPortWindowsOnly", writePort)));
            var options = new StackPanel { Orientation = Orientation.Horizontal };

            options.Children.Add(Pin(access));
            details.Children.Add(options);
            details.Children.Add(Label(Ui.Get("SessionIDRetrievedByViewer")));
            key.Text = sessionId;
            details.Children.Add(key);
            details.Children.Add(Label(Ui.Get("ViewersNeedARegisteredKeyAnd")));
        }
        else details.Children.Add(Label(Ui.Get("SecurePreview")));
        details.Children.Add(new Separator { Margin = new Thickness(0,10,0,4) });
        details.Children.Add(timeStatus);
        details.Children.Add(Label(Ui.Get("SetTheTimeRemainingFromNow")));
        var timing = new WrapPanel();
        timing.Children.Add(remaining);
        timing.Children.Add(Label(Ui.Get("Min")));
        timing.Children.Add(applyTime);
        details.Children.Add(timing);
        details.Children.Add(timeNote);
        applyTime.Click += (_,_) =>
        {
            if (finished) return;
            if (!int.TryParse(remaining.Text, out int value) || !LiveReceiver.ValidMinutes(value, replace: true))
            {
                timeNote.Text = Ui.Get("EnterAnIntegerFromTo");
                remaining.Focus();
                return;
            }
            remaining.IsEnabled = applyTime.IsEnabled = false;
            timeNote.Text = Ui.Get("Updating");
            TimeRequested?.Invoke(value);
        };
        access.Content = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var body = new DockPanel { Margin = new Thickness(14) };
        var header = new StackPanel();
        header.Children.Add(Label(encrypted ? "Ubuntu · E2EE · TLS 1.3" : local ? Ui.Get("BuiltInWindows") : "Ubuntu"));
        mode.FontSize = 16;
        mode.FontWeight = FontWeights.SemiBold;
        header.Children.Add(new Border
        {
            Background = (Brush)Application.Current.FindResource("ShellSurface"),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(12,3,12,3), Child = mode
        });
        header.Children.Add(stats);
        header.Children.Add(logState);
        var tools = new WrapPanel();
        var undo = new Button { Content = Ui.Get("Undo"), Command = System.Windows.Input.ApplicationCommands.Undo, CommandTarget = output };
        foreach (var button in new[] { toggle, protect, direct, edit, restoreDraft, mask, undo, publish, hold, discard }) tools.Children.Add(button);
        var rules = new Button { Content = Ui.Get("Masks") };
        rules.Click += (_,_) => Masks.Open(monitor);
        tools.Children.Add(rules);
        showMarks.Checked += (_,_) => undo.Visibility = Visibility.Collapsed;
        showMarks.Unchecked += (_,_) => undo.Visibility = Visibility.Visible;
        header.Children.Add(tools);
        output.AcceptsReturn = true;
        output.IsInactiveSelectionHighlightEnabled = true;
        output.SelectionChanged += (_,_) =>
        {
            if (!Masks.Managing || finished || showMarks.IsChecked == true || applyingMask) return;
            Masks.Preview(output.SelectedText);
            Refresh();
        };
        protect.Click += (_,_) =>
        {
            if (protection == "hold" && MessageBox.Show(monitor,
                Ui.Get("FinishedTypingOrSearchingDiscardThe"),
                Ui.Get("ReleaseInputProtection"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!finished && Full) Protect?.Invoke(protection == "hold" ? "liveResume" : "liveHold");
        };
        toggle.Click += (_,_) => SwitchMode(monitor);
        hold.Click += (_,_) => ResetView();
        discard.Click += (_,_) =>
        {
            if (finished || pending || !review) return;
            history = "";
            clear(); // Rotate generation before accepting any more terminal frames.
            ResetView();
            Masks.Preview("");
            DraftDiscarded?.Invoke();
        };
        restoreDraft.Click += (_,_) =>
        {
            if (originalDraft is not { } original || pending || editing || !review || approved != null || finished) return;
            BeginEdit();
            output.SelectAll();
            output.SelectedText = MonitorText.Render(original, false);
            output.Select(0, 0);
        };
        edit.Click += (_,_) => BeginEdit();
        mask.Click += (_,_) =>
        {
            if (pending || showMarks.IsChecked == true) return;
            if (!editing && Masks.Managing && output.SelectionLength > 0) BeginEdit();
            if (!editing) return;
            applyingMask = true;
            try
            {
                var before = output.Text;
                ShareWindow.MaskSelection(monitor, output);
                if (output.Text != before) MaskAudit?.Invoke("手動マスク操作", 1);
            }
            finally { applyingMask = false; Masks.Preview(""); Refresh(); }
        };
        output.TextChanged += (_,_) => UpdateDirect();
        direct.Click += (_,_) =>
        {
            if (!CanPublishDirect()) return;
            // Freeze the visible draft before either dialog can pump new frames.
            // On cancellation leave it private and editable for further review.
            BeginEdit();
            PublishFrozen();
        };
        publish.Click += (_,_) => PublishFrozen();
        void PublishFrozen()
        {
            bool Ready() => !finished && review && editing && !pending && approved == null &&
                !Masks.Managing && showMarks.IsChecked != true;
            if (!Ready()) return;
            int version = Version;
            var value = output.Text;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 24000)
            {
                MessageBox.Show(monitor, Ui.Get("EnterToCharacters"));
                return;
            }
            if (!Masks.CheckExport(monitor, output, MaskAudit, review: true)) return;
            if (MessageBox.Show(monitor, Ui.Get("EveryoneApprovedCanSeeThisEntire"),
                Ui.Get("Review"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || finished || Masks.Managing) return;
            if (!Ready() || version != Version || value != output.Text ||
                !Masks.CheckExport(monitor, output, MaskAudit, review: true)) return;
            if (!Ready() || version != Version || value != output.Text) return;
            history = approved = value;
            editing = false;
            output.IsUndoEnabled = false;
            output.IsReadOnly = true;
            pending = true;
            Version++;
            Refresh();
        }
        Refresh();
        header.Children.Add(update);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        var actions = new WrapPanel();
        actions.Children.Add(follow);
        actions.Children.Add(showMarks);
        showMarks.ToolTip = Ui.Get("ShowLineBreaksTabsAndESC");
        showMarks.Checked += (_,_) => SwitchMarks();
        showMarks.Unchecked += (_,_) => SwitchMarks();
        actions.Children.Add(Pin(monitor));
        var show = new Button { Content = Ui.Get("Credentials") };
        show.Click += (_,_) => { access.Show(); access.WindowState = WindowState.Normal; access.Activate(); };
        actions.Children.Add(show);
        var openViewers = requests;
        openViewers.Click += (_,_) => ShowViewers();
        actions.Children.Add(openViewers);
        SetupManager(manage, encrypted ? "" : local ? "http://127.0.0.1:18741/tail" : $"https://{host}:{readPort}/tail");
        var end = new Wpf.Ui.Controls.Button
        {
            Content = Ui.Get("StopSharing"), Appearance = Wpf.Ui.Controls.ControlAppearance.Danger,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ShareScreenStop20 }
        };
        end.Click += (_,_) => stop();
        actions.Children.Add(end);
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(actions);
        annotated.Visibility = Visibility.Collapsed;
        var views = new Grid();
        views.Children.Add(output);
        views.Children.Add(annotated);
        body.Children.Add(views);
        monitor.Content = body;
        follow.Checked += (_,_) => CurrentView.ScrollToEnd();
        foreach (var panel in new[] { access, monitor, viewers })
        {
            panel.Closing += (_, e) =>
            {
                if (finished) return;
                e.Cancel = true;
                if (panel == access) { access.Dispatcher.InvokeAsync(() => { if (!finished) access.Hide(); }); }
                else panel.WindowState = WindowState.Minimized;
            };
        }
    }

    bool applyingMask;
    bool CanPublishDirect() => review && !editing && approved == null && !pending && !finished &&
        !Masks.Managing && showMarks.IsChecked != true && !string.IsNullOrWhiteSpace(output.Text);

    void UpdateDirect()
    {
        direct.Visibility = review && !editing && approved == null ? Visibility.Visible : Visibility.Collapsed;
        direct.IsEnabled = CanPublishDirect();
    }

    void BeginEdit()
    {
        if (finished || editing || !review || pending || approved != null) return;
        showMarks.IsChecked = false;
        editing = true;
        originalDraft = nextOriginal = null;
        clear();
        output.IsReadOnly = false;
        output.UndoLimit = 30;
        output.IsUndoEnabled = true;
        output.Focus();
        Refresh();
    }

    void ManagementChanged()
    {
        if (finished) return;
        if (Masks.Managing)
        {
            showMarks.IsChecked = false;
            // Invalidate any in-flight acknowledgement. Never restore public mode on close.
            if (!review || approved != null)
            {
                if (approved != null)
                {
                    editing = true;
                    output.IsReadOnly = false;
                    output.UndoLimit = 30;
                    output.IsUndoEnabled = true;
                }
                review = true;
                protection = "";
                clear();
                approved = null;
                pending = true;
                Version++;
            }
            if (showMarks.IsChecked != true) Masks.Preview(output.SelectedText);
        }
        Refresh();
    }

    public void Show()
    {
        Masks.ManagementChanged += ManagementChanged;
        ManagementChanged();
        viewers.Show();
        monitor.Show();

    }

    public void ShowViewers()
    {
        if (finished) return;
        if (!viewers.IsVisible) viewers.Show();
        if (viewers.WindowState == WindowState.Minimized) viewers.WindowState = WindowState.Normal;
        viewers.Activate();
        viewers.Focus();
    }

    public event Action<string,bool>? ModeChanged;
    public void SwitchMode(Window owner)
    {
        if (finished || pending || Masks.Managing) return;
        if (review && MessageBox.Show(owner, Ui.Get("DiscardUnpublishedHistoryAndStreamFuture"),
            Ui.Get("SwitchToLive"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (finished || pending || Masks.Managing) return;
        history = "";
        review = !review;
        protection = "";
        clear();
        ResetView();
    }

    void ResetView()
    {
        originalDraft = nextOriginal = null;
        draftCount = nextCount = 0;
        approved = previous = null;
        editing = false;
        pending = true;
        Version++;
        output.IsUndoEnabled = false;
        output.IsReadOnly = true;
        annotated.Clear();
        output.Clear();
        update.Text = "";
        Refresh();
    }

    void Refresh()
    {
        bool frozen = Full && protection != "";
        protect.Visibility = Full ? Visibility.Visible : Visibility.Collapsed;
        protect.Content = protection == "hold" ? Ui.Get("Release") : Ui.Get("HoldProtection");
        protect.IsEnabled = !pending;
        mode.Text = pending ? Ui.Get("SwitchingWaitBeforeHandlingSensitiveData") :
            frozen ? (protection == "hold" ? Ui.Get("InputProtectedScreenFrozenUntilReleased") : Ui.Get("InputProtectedFrozenUntilTheLine")) :
            !review ? Ui.Get("LiveBuiltInMasksAndCustom", Masks.Items.Count) :
            approved != null ? Ui.Get("ReviewedSnapshotVisibleUntilYouMake") :
            editing ? (showMarks.IsChecked == true ? Ui.Get("PrivateReviewingHideControlCharactersTo") : Ui.Get("PrivateEditingCheckAllTextBefore")) : Ui.Get("PrivateLocalPreviewOnly");
        indicate(pending ? AccessMode.Switching : frozen ? AccessMode.Protected : !review ? AccessMode.Live : approved == null ? AccessMode.Blocked : AccessMode.Reviewed);
        mode.Foreground = pending || frozen ? Brushes.Wheat : !review ? Brushes.LightPink :
            approved != null ? Brushes.LightSkyBlue : Brushes.Aquamarine;
        toggle.Content = review ? Ui.Get("GoLive") : Ui.Get("ReviewMode");
        if (Masks.Managing && !pending && showMarks.IsChecked != true) mode.Text = Ui.Get("PrivateManagingMasks") +
            (editing ? Ui.Get("Editing") : Ui.Get("SelectTextToMask"));
        toggle.IsEnabled = !pending && !Masks.Managing;
        ModeChanged?.Invoke((string)toggle.Content, toggle.IsEnabled);
        restoreDraft.Visibility = review && !editing && approved == null && originalDraft != null
            ? Visibility.Visible : Visibility.Collapsed;
        restoreDraft.IsEnabled = !pending;
        UpdateDirect();
        edit.IsEnabled = review && !pending && !editing && approved == null;
        mask.IsEnabled = !pending && showMarks.IsChecked != true &&
            (editing || (Masks.Managing && output.SelectionLength > 0));
        publish.IsEnabled = editing && !pending && !Masks.Managing && showMarks.IsChecked != true;
        discard.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
        discard.IsEnabled = review && !pending;
        hold.IsEnabled = review && !pending && approved != null;
        hold.Content = Ui.Get("MakePrivate");
    }

    readonly FrameMaskCache frames = new();

    public string Snapshot(string raw, bool clipped, long frame)
    {
        if (review)
        {
            nextOriginal = null;
            nextCount = 0;
            if (editing || approved != null) return "";
            var draft = frames.Get(frame, Masks.Revision, Version, true, clipped,
                report => Masks.Filter(history + raw, clipped, report));
            var original = MonitorText.Draft(history, raw);
            nextOriginal = draft.Text == original ? null : original;
            nextCount = nextOriginal == null ? 0 : draft.Count;
            return draft.Text;
        }
        if (protection != "") return previous ?? "";
        var (safe, spans) = frames.Get(frame, Masks.Revision, Version, false, clipped,
            report => Masks.Filter(raw, clipped, report));
        if (spans > 0 && safe != previous) MaskAudit?.Invoke("フルライブ更新時の自動マスク", spans);
        return safe;
    }

    public string? Payload(string snapshot) => Masks.Managing ? null : review ? approved : snapshot;

    // Modeless so that publishing, chat and the receiver lease continue while waiting.
    public Window ShowReminder(int minutes, Action extend)
    {
        var dialog = Panel(Ui.Get("KinakoShellSharingEndsSoon"), 460, 190);
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Topmost = true;
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(Label(Ui.Get("FiveMinutesOrLessRemain")));
        body.Children.Add(Label(Ui.Get("SharingWillStopOnScheduleUnless")));
        var buttons = new WrapPanel { Margin = new Thickness(0,14,0,0) };
        var yes = new Button { Content = minutes + Ui.Get("MinMore") };
        var no = new Button { Content = Ui.Get("EndOnSchedule") };
        yes.Click += (_,_) => { if (!finished) extend(); dialog.Close(); };
        no.Click += (_,_) => dialog.Close();
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.Show();
        return dialog;
    }

    public LiveReceiver.Audience ChatAudience { get; private set; }

    public void Accepted(string value, LiveReceiver.Activity activity)
    {
        if (finished) return;
        var last = activity.LastRead?.ToLocalTime().ToString("HH:mm:ss") ?? Ui.Get("Never");
        timeStatus.Text = Ui.Get("MinSLeftEndsMMDd", activity.Seconds / 60, activity.Seconds % 60, DateTime.Now.AddSeconds(activity.Seconds));
        ChatAudience = LiveReceiver.Audience.Count(activity.Viewers);
        UpdateRoster(activity);
        if (review && approved != null && activity.ReviewClosed)
        {
            ResetView();
            return;
        }
        stats.Text = Ui.Get("SSEReadsLastLeft", activity.Streams, activity.Reads, last, activity.Seconds/60, activity.Seconds%60);
        pending = false;
        Refresh();
        if (editing || approved != null)
        {
            update.Text = Ui.Get("FrozenNewOutputPrivateN", output.Text.Length);
            if (editing) update.Text += Ui.Get("AutoMaskedOnFreeze", draftCount);
            return;
        }
        if (Masks.Managing && showMarks.IsChecked != true && (output.SelectionLength > 0 || output.IsMouseCaptureWithin))
        {
            update.Text = Ui.Get("SelectionActiveClearItToResume");
            return;
        }
        if (review)
        {
            originalDraft = nextOriginal;
            draftCount = nextCount;
            Refresh();
        }
        Display(value);
    }

    TextBox CurrentView => showMarks.IsChecked == true ? annotated : output;

    void SwitchMarks()
    {
        var show = showMarks.IsChecked == true;
        var offset = (show ? output : annotated).VerticalOffset;
        if (show) annotated.Text = MonitorText.Render(editing || approved != null ? output.Text : previous ?? "", true);
        else if (!editing && approved == null) output.Text = MonitorText.Render(previous ?? "", false);
        output.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        annotated.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) annotated.Clear();
        ScrollView(offset);
        Refresh();
    }

    void ScrollView(double offset)
    {
        if (follow.IsChecked == true && !editing) CurrentView.ScrollToEnd();
        else CurrentView.ScrollToVerticalOffset(offset);
    }

    void Display(string value)
    {
        if (finished) return;
        update.Text = Ui.Get("UpdatedHHMmSsN", DateTime.Now, value.Length);
        if (review) update.Text += Ui.Get("AutoMasked", draftCount);
        if (previous == value) return;
        previous = value;
        var offset = CurrentView.VerticalOffset;
        CurrentView.Text = MonitorText.Render(value, showMarks.IsChecked == true);
        ScrollView(offset);
    }

    static string VisibleText(string value)
    {
        var display = new StringBuilder();
        foreach (var ch in value)
        {
            if (ch == '\n') display.AppendLine();
            else if (ch == '\r') display.Append('␍');
            else if (ch == '\x1b') display.Append('␛');
            else if (char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
                display.Append($"\\u{(int)ch:X4}");
            else display.Append(ch);
        }
        return display.ToString();
    }

    public void Finish()
    {
        if (finished) return;
        finished = true;
        Masks.ManagementChanged -= ManagementChanged;
        Masks.Preview("");
        foreach (var window in testWindows.ToArray()) window.Close();
        output.IsUndoEnabled = false;
        originalDraft = nextOriginal = null;
        sessionId = "";
        previous = null;
        approved = null;
        key.Clear();
        annotated.Clear();
        output.Clear();
        access.Close();
        monitor.Close();
        roster.ItemsSource = null;
        viewers.Close();
    }
}
