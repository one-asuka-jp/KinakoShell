using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KinakoShell;

internal sealed class ChatPane : DockPanel
{
    readonly TextBox history = new()
    {
        IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = Brushes.Transparent, Foreground = Brushes.WhiteSmoke,
        BorderThickness = new Thickness(0), Padding = new Thickness(10)
    };
    readonly TextBox input = new()
    {
        MaxLength = 500, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
        MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BorderThickness = new Thickness(1), MinHeight = 44,
        Padding = new Thickness(7), Margin = new Thickness(8)
    };
    readonly Button send = new() { Content = "送信", Margin = new Thickness(8) };
    readonly TextBlock hint = new() { Margin = new Thickness(8), Foreground = Brushes.Wheat };
    long latest;
    bool busy;

    public ChatPane(Func<string,Task<int>> post, Action<string>? insert = null)
    {
        const double initialWidth = 294;
        Width = initialWidth;
        MinWidth = 270;
        var grip = new System.Windows.Controls.Primitives.Thumb
        {
            Width = 10, Cursor = Cursors.SizeWE, Background = Brushes.SteelBlue,
            ToolTip = "左右にドラッグして幅を調整・ダブルクリックで元の幅に戻す"
        };
        SetDock(grip, Dock.Left);
        Children.Add(grip);
        grip.DragDelta += (_, e) => Width = Math.Clamp(ActualWidth - e.HorizontalChange, MinWidth, MaxWidth);
        grip.MouseDoubleClick += (_, _) => Width = initialWidth;
        Window? host = null;
        void LimitWidth(object? sender, SizeChangedEventArgs? args)
        {
            if (host != null) MaxWidth = Math.Max(MinWidth, host.ActualWidth - 320);
        }
        Loaded += (_, _) =>
        {
            host = Window.GetWindow(this);
            if (host != null) host.SizeChanged += LimitWidth;
            LimitWidth(null, null);
        };
        Unloaded += (_, _) =>
        {
            if (host != null) host.SizeChanged -= LimitWidth;
            host = null;
        };
        Background = new SolidColorBrush(Color.FromRgb(25,35,48));
        var title = new TextBlock { Text = "セッションチャット", FontWeight = FontWeights.Bold,
            Foreground = Brushes.White, Margin = new Thickness(10) };
        SetDock(title, Dock.Top);
        Children.Add(title);
        foreach (UIElement item in new UIElement[] { send, input, hint })
        {
            SetDock(item, Dock.Bottom);
            Children.Add(item);
        }
        if (insert != null)
        {
            var paste = new Button { Content = "選択範囲をシェルへ挿入", IsEnabled = false,
                ToolTip = "会話から1行以内を選択してください。Enter は送りません。" };
            history.IsInactiveSelectionHighlightEnabled = true;
            history.SelectionChanged += (_,_) => paste.IsEnabled = history.SelectionLength > 0;
            paste.Click += (_,_) => insert(history.SelectedText);
            SetDock(paste, Dock.Bottom);
            Children.Add(paste);
        }
        Children.Add(history);
        Refresh(null);
        send.Click += async (_,_) => await Submit();
        input.KeyDown += async (_,e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            await Submit();
        };

        async Task Submit()
        {
            if (busy || !input.IsEnabled || string.IsNullOrWhiteSpace(input.Text)) return;
            busy = input.IsReadOnly = true;
            int status;
            try { status = await post(input.Text); }
            catch { status = 0; }
            finally { busy = input.IsReadOnly = false; }
            if (status == 204) input.Clear();
            if (!input.IsEnabled) return;
            hint.Text = status switch
            {
                204 => "全員に送信済み • 画面非公開中も有効",
                429 => "1秒以上空けてください",
                400 => "改行なしで500文字以内です",
                _ => "送信を確認できません"
            };
            input.Focus();
        }
    }

    public void Refresh(LiveReceiver.ChatLine[]? lines)
    {
        if (lines == null)
        {
            input.IsEnabled = send.IsEnabled = false;
            history.Clear();
            latest = 0;
            hint.Text = "接続・承認待ち（Receiver 0.16）";
            return;
        }
        if (!input.IsEnabled) hint.Text = "画面非公開中も全員に送信  •  Enter";
        input.IsEnabled = send.IsEnabled = true;
        if (lines.Length == 0 || latest == lines[^1].Id) return;
        latest = lines[^1].Id;
        history.Text = string.Join("\n\n", lines.Select(m =>
            $"{m.Time.LocalDateTime:HH:mm}  {m.Code}  {m.Name}  {m.Fingerprint[..Math.Min(10,m.Fingerprint.Length)]}\n{m.Message}"));
        history.ScrollToEnd();
    }
}
