using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text;

namespace KinakoShell;

internal sealed partial class LivePanels
{
    static readonly Brush Light = Brushes.AliceBlue;
    readonly Window access = Panel("KinakoShell  |  認証情報", 580, 520);
    readonly Window viewers = Panel("KinakoShell  |  閲覧者管理", 1154, 580);

    readonly Window monitor = Panel("KinakoShell  |  ライブモニター", 840, 620);
    readonly TextBox key = Field();
    readonly TextBlock timeStatus = Label("終了予定を取得中…");
    readonly TextBlock timeNote = Label("");
    readonly TextBox remaining = new() { Width = 84, MaxLength = 4, Padding = new Thickness(6) };
    readonly Button applyTime = new() { Content = "残り時間を変更" };
    public event Action<int>? TimeRequested;

    public void TimeResult(string message)
    {
        timeNote.Text = message;
        remaining.IsEnabled = applyTime.IsEnabled = true;
    }
    readonly TextBox output = Field();
    readonly TextBox annotated = Field();
    readonly CheckBox showMarks = Option("制御文字を表示", false);

    readonly CheckBox follow = Option("末尾を追う", true);
    readonly TextBlock update = Label("最初の更新を待っています");
    readonly TextBlock mode = Label("");
    readonly TextBlock logState = Label("ログ保存オフ");
    public event Action<string,int>? MaskAudit;
    public void ShowLog(bool events, bool masked, bool raw)
    {
        if (!events && !masked) return;
        logState.Text = "ログ保存中　" + string.Join(" / ", new[] {
            masked ? "マスク済み公開画面" : null, events ? "セッション記録" : null,
            raw ? "未加工出力あり" : null }.Where(x => x != null));
        logState.Foreground = raw ? Brushes.LightPink : Brushes.LightSkyBlue;
    }
    public void LogError()
    {
        logState.Text = "ログ保存失敗 • 記録停止";
        logState.Foreground = Brushes.LightPink;
    }
    readonly TextBlock stats = Label("");
    readonly Button toggle = new();
    readonly Button restoreDraft = new() { Content = "原文に戻して編集", ToolTip = "自動マスク前の下書きを手元だけに表示します" };
    string? originalDraft;
    int draftCount;
    string? nextOriginal;
    int nextCount;
    readonly Button edit = new() { Content = "固定して編集" };
    readonly Button mask = new() { Content = "選択と同じ文字列をマスク" };
    readonly Button publish = new() { Content = "編集内容を公開" };
    public event Action? DraftDiscarded;
    readonly Button discard = new()
    {
        Content = "今回の記録範囲を公開しない",
        ToolTip = "モニターの履歴、編集中の内容と保留分を破棄し、閲覧禁止で取得を再開します。保存済みのログは残ります。"
    };
    readonly Button hold = new() { Content = "閲覧禁止に戻す" };
    readonly Action clear;
    readonly Action<string> indicate;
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
        var pin = Option("最前面", false);
        pin.Checked += (_,_) => window.Topmost = true;
        pin.Unchecked += (_,_) => window.Topmost = false;
        return pin;
    }

    public LivePanels(string host, int readPort, int writePort, string id, bool local, Action stop, bool reviewMode, Action clearBuffer, Action<string> showMode, Func<LiveReceiver.Decision,Task<bool>> manage)
    {
        sessionId = id;
        review = reviewMode;
        clear = clearBuffer;
        indicate = showMode;
        var details = new StackPanel { Margin = new Thickness(16) };
        var url = Field();
        url.Text = $"https://{host}:{readPort}/tail\r\nhttps://{host}:{readPort}/events";
        details.Children.Add(Label("GET   /   随時取得・SSE 配信"));
        details.Children.Add(url);
        if (!local) details.Children.Add(Label($"配信者用 HTTPS ポート {writePort}（Windows 専用）"));
        var options = new StackPanel { Orientation = Orientation.Horizontal };

        options.Children.Add(Pin(access));
        details.Children.Add(options);
        details.Children.Add(Label("セッション ID（閲覧ツールが自動取得）"));
        key.Text = sessionId;
        details.Children.Add(key);
        details.Children.Add(Label("閲覧には鍵の登録と今回の承認が必要です。秘密鍵は VM 内で管理してください。"));
        details.Children.Add(new Separator { Margin = new Thickness(0,10,0,4) });
        details.Children.Add(timeStatus);
        details.Children.Add(Label("変更時点からの残り時間を指定します（1～1440分）。"));
        var timing = new WrapPanel();
        timing.Children.Add(remaining);
        timing.Children.Add(Label(" 分  "));
        timing.Children.Add(applyTime);
        details.Children.Add(timing);
        details.Children.Add(timeNote);
        applyTime.Click += (_,_) =>
        {
            if (finished) return;
            if (!int.TryParse(remaining.Text, out int value) || !LiveReceiver.ValidMinutes(value, replace: true))
            {
                timeNote.Text = "1～1440の整数を入力してください。";
                remaining.Focus();
                return;
            }
            remaining.IsEnabled = applyTime.IsEnabled = false;
            timeNote.Text = "変更中…";
            TimeRequested?.Invoke(value);
        };
        access.Content = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var body = new DockPanel { Margin = new Thickness(14) };
        var header = new StackPanel();
        header.Children.Add(Label(local ? "Windows 内蔵" : "Ubuntu"));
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
        var undo = new Button { Content = "元に戻す", Command = System.Windows.Input.ApplicationCommands.Undo, CommandTarget = output };
        foreach (var button in new[] { toggle, protect, edit, restoreDraft, mask, undo, publish, hold, discard }) tools.Children.Add(button);
        var rules = new Button { Content = "マスク管理…" };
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
                "入力や検索を終了しましたか？保護中の画面を破棄し、今後の出力からモニターを更新します。",
                "入力保護の解除", MessageBoxButton.YesNo, MessageBoxImage.Warning,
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
        publish.Click += (_,_) =>
        {
            if (Masks.Managing || !editing || pending) return;
            var value = output.Text;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 24000)
            {
                MessageBox.Show(monitor, "空欄を避け、24,000文字以内に編集してください。");
                return;
            }
            if (!Masks.CheckExport(monitor, output, MaskAudit, review: true)) return;
            if (MessageBox.Show(monitor, "閲覧禁止に戻すか配信を終了するまで表示中の全文を公開します。秘密情報と同じ値の再出現箇所をすべて確認しましたか？",
                "随時確認", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || finished || Masks.Managing) return;
            if (value != output.Text || !Masks.CheckExport(monitor, output, MaskAudit, review: true)) return;
            history = approved = value;
            editing = false;
            output.IsUndoEnabled = false;
            output.IsReadOnly = true;
            pending = true;
            Version++;
            Refresh();
        };
        Refresh();
        header.Children.Add(update);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        var actions = new WrapPanel();
        actions.Children.Add(follow);
        actions.Children.Add(showMarks);
        showMarks.ToolTip = "改行・タブ・ESC などを記号で確認します。送信内容は変わりません。";
        showMarks.Checked += (_,_) => SwitchMarks();
        showMarks.Unchecked += (_,_) => SwitchMarks();
        actions.Children.Add(Pin(monitor));
        var show = new Button { Content = "認証情報" };
        show.Click += (_,_) => { access.Show(); access.WindowState = WindowState.Normal; access.Activate(); };
        actions.Children.Add(show);
        var openViewers = requests;
        openViewers.Click += (_,_) => ShowViewers();
        actions.Children.Add(openViewers);
        SetupManager(manage, local ? "http://127.0.0.1:18741/tail" : $"https://{host}:{readPort}/tail");
        var end = new Wpf.Ui.Controls.Button
        {
            Content = "共有停止", Appearance = Wpf.Ui.Controls.ControlAppearance.Danger,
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
        if (review && MessageBox.Show(owner, "未公開の履歴を破棄し、登録済み文字列を自動マスクして今後の出力を配信しますか？",
            "フルライブに切り替え", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
        protect.Content = protection == "hold" ? "保護解除" : "保護を固定";
        protect.IsEnabled = !pending;
        mode.Text = pending ? "切り替え中 • 完了まで機密操作をお待ちください" :
            frozen ? (protection == "hold" ? "入力保護中 • 手動解除まで公開画面を固定" : "入力保護中 • Enter 後の改行まで公開画面を固定") :
            !review ? $"● フルライブ • 組み込みマスク＋登録 {Masks.Items.Count} 件" :
            approved != null ? "● 確定文のみ公開中 • 閲覧禁止に戻すまで維持" :
            editing ? (showMarks.IsChecked == true ? "閲覧禁止 • 確認中（制御文字の表示をオフにすると編集に戻ります）" : "閲覧禁止 • 編集中（公開前に全文を確認してください）") : "閲覧禁止 • 手元のみ表示中";
        indicate(pending ? "切替中" : frozen ? "入力保護中" : !review ? "フルライブ" : approved == null ? "閲覧禁止" : "確定文のみ");
        mode.Foreground = pending || frozen ? Brushes.Wheat : !review ? Brushes.LightPink :
            approved != null ? Brushes.LightSkyBlue : Brushes.Aquamarine;
        toggle.Content = review ? "フルライブへ" : "随時確認へ";
        if (Masks.Managing && !pending && showMarks.IsChecked != true) mode.Text = "閲覧禁止 • マスク管理中   " +
            (editing ? "編集中" : "対象を選択してマスクできます");
        toggle.IsEnabled = !pending && !Masks.Managing;
        ModeChanged?.Invoke((string)toggle.Content, toggle.IsEnabled);
        restoreDraft.Visibility = review && !editing && approved == null && originalDraft != null
            ? Visibility.Visible : Visibility.Collapsed;
        restoreDraft.IsEnabled = !pending;
        edit.IsEnabled = review && !pending && !editing && approved == null;
        mask.IsEnabled = !pending && showMarks.IsChecked != true &&
            (editing || (Masks.Managing && output.SelectionLength > 0));
        publish.IsEnabled = editing && !pending && !Masks.Managing && showMarks.IsChecked != true;
        discard.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
        discard.IsEnabled = review && !pending;
        hold.IsEnabled = review && !pending && approved != null;
        hold.Content = "閲覧禁止に戻す";
    }

    public string Snapshot(string raw, bool clipped)
    {
        if (review)
        {
            nextOriginal = null;
            nextCount = 0;
            if (editing || approved != null) return "";
            var draft = MonitorText.Review(history, raw, clipped, Masks.Filter);
            nextOriginal = draft.Original;
            nextCount = draft.Count;
            return draft.Text;
        }
        if (protection != "") return previous ?? "";
        int spans = 0;
        var safe = Masks.Filter(raw, clipped, n => spans = n);
        if (spans > 0 && safe != previous) MaskAudit?.Invoke("フルライブ更新時の自動マスク", spans);
        return safe;
    }

    public string? Payload(string snapshot) => Masks.Managing ? null : review ? approved : snapshot;

    // Modeless so that publishing, chat and the receiver lease continue while waiting.
    public Window ShowReminder(int minutes, Action extend)
    {
        var dialog = Panel("KinakoShell  |  配信終了のお知らせ", 460, 190);
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Topmost = true;
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(Label("配信終了まで残り5分以内です。"));
        body.Children.Add(Label("操作しなければ予定時刻に共有を終了します。"));
        var buttons = new WrapPanel { Margin = new Thickness(0,14,0,0) };
        var yes = new Button { Content = minutes + "分延長" };
        var no = new Button { Content = "予定どおり終了" };
        yes.Click += (_,_) => { if (!finished) extend(); dialog.Close(); };
        no.Click += (_,_) => dialog.Close();
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.Show();
        return dialog;
    }

    public void Accepted(string value, LiveReceiver.Activity activity)
    {
        if (finished) return;
        var last = activity.LastRead?.ToLocalTime().ToString("HH:mm:ss") ?? "未取得";
        timeStatus.Text = $"残り {activity.Seconds / 60}分 {activity.Seconds % 60:00}秒    終了予定 {DateTime.Now.AddSeconds(activity.Seconds):MM/dd HH:mm:ss}";
        UpdateRoster(activity);
        if (review && approved != null && activity.ReviewClosed)
        {
            ResetView();
            return;
        }
        stats.Text = $"SSE 接続 {activity.Streams}    累計取得 {activity.Reads}    最終取得 {last}    残り {activity.Seconds/60:00}:{activity.Seconds%60:00}";
        pending = false;
        Refresh();
        if (editing || approved != null)
        {
            update.Text = $"固定中 • 新しい出力は非公開    {output.Text.Length:N0} / 24,000";
            if (editing) update.Text += $"    固定時の自動マスク {draftCount} 件";
            return;
        }
        if (Masks.Managing && showMarks.IsChecked != true && (output.SelectionLength > 0 || output.IsMouseCaptureWithin))
        {
            update.Text = "範囲選択中 • 選択解除で表示を更新します";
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
        update.Text = $"最終更新 {DateTime.Now:HH:mm:ss}    {value.Length:N0} / 24,000";
        if (review) update.Text += $"    自動マスク {draftCount} 件";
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
