using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;

namespace KinakoShell;

internal sealed class ChatPane : DockPanel
{
    readonly ChatColors colors;
    int colorVersion;
    readonly System.Windows.Controls.Primitives.ToggleButton namesOnly = new()
    {
        IsChecked = true, Content = Ui.Get("ChatNamesOnly"), Margin = new Thickness(8),
        ToolTip = Ui.Get("ChatNamesHelp"), MinHeight = 32
    };
    readonly Dictionary<long,(Run Name,Run Detail)> headers = new();
    LiveReceiver.ChatLine[] visible = [];
    static readonly Brush Ink = Brushes.MidnightBlue;
    static readonly Brush Muted = Brushes.DarkSlateGray;

    readonly string? publisher;
    string DisplayName(LiveReceiver.ChatLine line) =>
        line.Code == "HOST" ? publisher ?? line.Name : line.Name;

    static string Speaker(LiveReceiver.ChatLine line) => line.Code == "HOST" ? "HOST" : line.Fingerprint;

    void UpdateHeaders()
    {
        bool compact = namesOnly.IsChecked == true;
        var reused = visible.GroupBy(m => colors.OnWhite(Speaker(m)))
            .Where(group => group.Select(Speaker).Distinct().Skip(1).Any())
            .Select(group => group.Key).ToHashSet();
        var duplicates = visible.GroupBy(DisplayName,StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(m => (m.Code,m.Fingerprint)).Distinct().Skip(1).Any())
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in visible)
        {
            var header = headers[m.Id];
            var name = DisplayName(m);
            string label = string.IsNullOrWhiteSpace(name) ? m.Code :
                compact && !duplicates.Contains(name) && !reused.Contains(colors.OnWhite(Speaker(m))) ? name : $"{name} ({m.Code})";
            string detail = compact ? "" : $"{m.Time.LocalDateTime:HH:mm}  " +
                (m.Fingerprint.Length == 0 ? "" : m.Fingerprint[..Math.Min(10,m.Fingerprint.Length)] + "  ");
            if (header.Name.Text != label) header.Name.Text = label;
            if (header.Detail.Text != detail) header.Detail.Text = detail;
        }
    }

    void ClearHistory()
    {
        history.Document.Blocks.Clear();
        headers.Clear();
        visible = [];
        latest = 0;
    }
    readonly RichTextBox history = new()
    {
        IsReadOnly = true, IsUndoEnabled = false, IsDocumentEnabled = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Background = Brushes.White, Foreground = Ink,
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

    readonly Run status = new() { FontSize = 13, FontWeight = FontWeights.SemiBold };
    LiveReceiver.Audience? displayed;
    void UpdateStatus(LiveReceiver.Audience audience)
    {
        if (displayed == audience) return;
        displayed = audience;
        (status.Text,status.Foreground) = audience.Mode switch
        {
            LiveReceiver.ChatMode.Encrypted => ("● " + Ui.Get("ChatE2EEOn"), Brushes.Aquamarine),
            LiveReceiver.ChatMode.Plain => ("● " + Ui.Get("ChatNoE2EE"), Brushes.Orange),
            LiveReceiver.ChatMode.Mixed => ("● " + Ui.Get("ChatMixed"), Brushes.Yellow),
            _ => ("● " + Ui.Get("ChatWaiting"), Brushes.LightGray)
        };
        status.ToolTip = Ui.Get("ChatCounts", audience.Encrypted, audience.Plain);
    }

    public ChatPane(ChatColors colors, Func<string,Task<int>> post, Action<string>? insert = null, string? publisher = null)
    {
        this.publisher = publisher;
        this.colors = colors;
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
        title.Inlines.Add(new Run("   "));
        title.Inlines.Add(status);
        title.TextWrapping = TextWrapping.Wrap;
        SetDock(title, Dock.Top);
        Children.Add(title);
        var actions = new DockPanel { LastChildFill = false };
        SetDock(send, Dock.Right);
        actions.Children.Add(send);
        actions.Children.Add(namesOnly);
        namesOnly.Click += (_,_) =>
        {
            bool follow = history.VerticalOffset + history.ViewportHeight >= history.ExtentHeight - 4;
            UpdateHeaders();
            if (follow) history.ScrollToEnd();
        };
        foreach (UIElement item in new UIElement[] { actions, input, hint })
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
        Children.Add(new Border {
            Child = history, Background = Brushes.White, BorderBrush = Brushes.LightSteelBlue,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(3), Margin = new Thickness(8,0,8,8)
        });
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

    public void Refresh(LiveReceiver.ChatLine[]? lines, LiveReceiver.Audience audience = default)
    {
        UpdateStatus(audience);
        if (lines == null)
        {
            input.IsEnabled = send.IsEnabled = false;
            ClearHistory();
            hint.Text = Ui.Get("WaitingForConnectionOrApproval");
            return;
        }
        if (!input.IsEnabled) hint.Text = Ui.Get("EnterSendsToAllEvenIn");
        input.IsEnabled = send.IsEnabled = true;
        if (lines.Length == 0)
        {
            ClearHistory();
            return;
        }
        if (latest == lines[^1].Id && colorVersion == colors.Version) return;
        bool follow = latest == 0 || history.VerticalOffset + history.ViewportHeight >= history.ExtentHeight - 4;
        if (colorVersion != colors.Version)
        {
            ClearHistory();
            colorVersion = colors.Version;
        }
        var blocks = history.Document.Blocks;
        foreach (var old in blocks.OfType<Paragraph>().Where(b => b.Tag is long id && id < lines[0].Id).ToArray())
        {
            headers.Remove((long)old.Tag);
            blocks.Remove(old);
        }
        foreach (var m in lines.Where(m => m.Id > latest))
        {
            bool host = m.Code == "HOST";
            var accent = colors.OnWhite(Speaker(m));
            var box = new Paragraph {
                Tag = m.Id, BorderBrush = accent, BorderThickness = new Thickness(5,0,0,0), LineHeight = 25,
                Margin = new Thickness(0,0,0,8), Padding = new Thickness(0,6,7,8),
                Background = host ? Brushes.AliceBlue : Brushes.White, Foreground = Ink
            };
            var band = new Span {
                TextDecorations = new TextDecorationCollection {
                    new TextDecoration(TextDecorationLocation.Baseline, new Pen(accent,3),
                        5, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel)
                }
            };
            var marker = new Run("●\u00A0") {
                Foreground = host ? Brushes.RoyalBlue : m.ViaE2EE ? Brushes.Green : Brushes.Chocolate,
                FontSize = 16,
                ToolTip = host ? Ui.Get("Publisher") : m.ViaE2EE ? Ui.Get("ChatE2EEOn") : Ui.Get("ChatNoE2EE")
            };
            var name = new Run { Foreground = host ? Ink : accent, FontWeight = FontWeights.Bold, FontSize = 15 };
            var detail = new Run { Foreground = Muted, FontSize = 12 };
            headers[m.Id] = (name,detail);
            band.Inlines.Add(new Run("\u00A0\u00A0"));
            band.Inlines.Add(detail);
            band.Inlines.Add(marker);
            band.Inlines.Add(name);
            box.Inlines.Add(band);
            box.Inlines.Add(new Run(" │ ") { Foreground = accent });
            box.Inlines.Add(new Run(m.Message));
            blocks.Add(box);
        }
        visible = lines;
        UpdateHeaders();
        latest = lines[^1].Id;
        if (follow) history.ScrollToEnd();
    }
}
