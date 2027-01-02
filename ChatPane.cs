using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;

namespace KinakoShell;

internal sealed class ChatPane : DockPanel
{
    readonly ChatColors colors;
    readonly bool encrypted;
    int colorVersion;
    readonly RichTextBox history = new()
    {
        IsReadOnly = true, IsUndoEnabled = false, IsDocumentEnabled = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Background = Brushes.Transparent, Foreground = Brushes.White,
        BorderThickness = new Thickness(0), Padding = new Thickness(0),
        Document = new FlowDocument { PagePadding = new Thickness(8), FontSize = 14, FontFamily = new FontFamily("Yu Gothic UI") }
    };
    readonly TextBox input = new()
    {
        MaxLength = 500, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
        MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BorderThickness = new Thickness(1), MinHeight = 44,
        Padding = new Thickness(7), Margin = new Thickness(8)
    };
    readonly Button send = new() { Content = Ui.Get("Send"), Margin = new Thickness(8) };
    readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), Foreground = Brushes.Wheat };
    long latest;
    bool busy;

    public ChatPane(ChatColors colors, bool encrypted, Func<string,Task<int>> post, Action<string>? insert = null)
    {
        this.colors = colors;
        this.encrypted = encrypted;
        const double initialWidth = 294;
        Width = initialWidth;
        MinWidth = 270;
        var grip = new System.Windows.Controls.Primitives.Thumb
        {
            Width = 10, Cursor = Cursors.SizeWE, Background = Brushes.SteelBlue,
            ToolTip = Ui.Get("DragToResizeDoubleClickTo")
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
        var title = new TextBlock { Text = Ui.Get("SessionChat"), FontWeight = FontWeights.Bold,
            Foreground = Brushes.White, Margin = new Thickness(10) };
        var badge = new TextBlock { Text = encrypted ? "● E2EE" : "● " + Ui.Get("ChatNoE2EE"),
            Foreground = encrypted ? Brushes.Aquamarine : Brushes.Orange, Margin = new Thickness(10,10,10,0) };
        SetDock(badge,Dock.Top);
        Children.Add(badge);
        SetDock(title, Dock.Top);
        Children.Add(title);
        foreach (UIElement item in new UIElement[] { send, input, hint })
        {
            SetDock(item, Dock.Bottom);
            Children.Add(item);
        }
        if (insert != null)
        {
            var paste = new Button { Content = Ui.Get("InsertSelectionIntoShell"), IsEnabled = false,
                ToolTip = Ui.Get("SelectUpToOneLineEnter") };
            history.IsInactiveSelectionHighlightEnabled = true;
            history.SelectionChanged += (_,_) => paste.IsEnabled = !history.Selection.IsEmpty;
            paste.Click += (_,_) => insert(history.Selection.Text);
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
                204 => Ui.Get("SentToAllEvenWithScreen"),
                429 => Ui.Get("WaitAtLeastOneSecond"),
                400 => Ui.Get("UpToCharactersOnOneLine"),
                _ => Ui.Get("DeliveryUnconfirmed")
            };
            input.Focus();
        }
    }

    public void Refresh(LiveReceiver.ChatLine[]? lines)
    {
        if (lines == null)
        {
            input.IsEnabled = send.IsEnabled = false;
            history.Document.Blocks.Clear();
            latest = 0;
            hint.Text = Ui.Get("WaitingForConnectionOrApproval");
            return;
        }
        if (!input.IsEnabled) hint.Text = Ui.Get("EnterSendsToAllEvenIn");
        input.IsEnabled = send.IsEnabled = true;
        if (lines.Length == 0)
        {
            history.Document.Blocks.Clear();
            latest = 0;
            return;
        }
        if (latest == lines[^1].Id && colorVersion == colors.Version) return;
        bool follow = latest == 0 || history.VerticalOffset + history.ViewportHeight >= history.ExtentHeight - 4;
        if (colorVersion != colors.Version)
        {
            history.Document.Blocks.Clear();
            latest = 0;
            colorVersion = colors.Version;
        }
        var blocks = history.Document.Blocks;
        foreach (var old in blocks.OfType<Paragraph>().Where(b => b.Tag is long id && id < lines[0].Id).ToArray())
            blocks.Remove(old);
        foreach (var m in lines.Where(m => m.Id > latest))
        {
            bool host = m.Code == "HOST";
            var accent = colors.Get(host ? "HOST" : m.Fingerprint);
            var box = new Paragraph {
                Tag = m.Id, BorderBrush = accent, BorderThickness = new Thickness(3,1,1,1),
                Margin = new Thickness(0,0,0,9), Padding = new Thickness(8,6,8,8),
                Background = new SolidColorBrush(Color.FromRgb(16,28,42)), Foreground = Brushes.White
            };
            box.Inlines.Add(new Run("● ") { Foreground = host ? Brushes.White : encrypted ? Brushes.Aquamarine : Brushes.Orange });
            box.Inlines.Add(new Run(m.Code + "  " + (host ? Ui.Get("Publisher") : m.Name)) {
                Foreground = accent, FontWeight = FontWeights.Bold });
            box.Inlines.Add(new Run($"  {m.Time.LocalDateTime:HH:mm}  {m.Fingerprint[..Math.Min(10,m.Fingerprint.Length)]}") {
                Foreground = Brushes.LightGray, FontSize = 12 });
            box.Inlines.Add(new LineBreak());
            box.Inlines.Add(new Run(m.Message));
            blocks.Add(box);
        }
        latest = lines[^1].Id;
        if (follow) history.ScrollToEnd();
    }
}
