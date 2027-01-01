using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace KinakoShell;

internal sealed partial class LivePanels
{
    readonly ListView roster = new() { SelectionMode = SelectionMode.Single };
    readonly TextBlock summary = Label("閲覧要求を待っています");
    readonly TextBlock detail = Label("行を選択して鍵を照合してください。");
    readonly TextBox alias = new()
    {
        BorderThickness = new Thickness(1),
        FontSize = 16, Padding = new Thickness(10,6,10,6), MaxLength = 40,
        IsReadOnly = true, IsUndoEnabled = false, VerticalContentAlignment = VerticalAlignment.Center
    };
    readonly TextBlock result = Label("");
    readonly Button requests = new() { Content = "閲覧者管理" };
    LiveReceiver.Viewer? selected;
    bool refreshing, managing;
    record Row(string Code, string State, string Name, string Label, string Address, string Requested, string Approved, string Last,
        long Reads, int Active, string ShortKey, LiveReceiver.Viewer Entry);

    static string StateName(string state) => state switch
    {
        "unknown" => "登録待ち", "pending" => "承認待ち", "approved" => "許可", "rejected" => "拒否",
        "banned" => "禁止", "revoked" => "失効", _ => "不明"
    };

    void SetupManager(Func<LiveReceiver.Decision,Task<bool>> manage, string endpoint)
    {
        var layout = new DockPanel { Margin = new Thickness(14) };
        var top = new StackPanel();
        top.Children.Add(summary);
        top.Children.Add(Label("公開鍵ごとに1行。申告名・IP は参考情報です。本人と別経路で指紋を照合してから承認してください。"));
        top.Children.Add(Pin(viewers));
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        var grid = new GridView();
        foreach (var (title, prop, width) in new[] {
            ("ID","Code",62),("状態","State",82),("登録名","Name",130),("最終取得","Last",92),("申告名","Label",118),
            ("接続元 IP","Address",132),("申請時刻","Requested",92),("承認時刻","Approved",92),("取得","Reads",55),("SSE","Active",48),("鍵指紋","ShortKey",130) })
            grid.Columns.Add(new GridViewColumn { Header = title, Width = width, DisplayMemberBinding = new Binding(prop) });
        roster.View = grid;
        roster.SelectionChanged += (_,_) =>
        {
            if (refreshing) return;
            selected = (roster.SelectedItem as Row)?.Entry;
            alias.Text = selected?.Name ?? "";
            result.Text = "";
            Describe();
        };
        var bottom = new StackPanel();
        bottom.Children.Add(detail);
        bottom.Children.Add(Label("登録名（英数字・日本語・空白・ . _ - で40文字以内）"));
        bottom.Children.Add(alias);
        var menu = new ContextMenu();
        roster.PreviewMouseRightButtonDown += (_, e) =>
        {
            roster.ContextMenu = null;
            if (e.OriginalSource is not DependencyObject hit ||
                ItemsControl.ContainerFromElement(roster, hit) is not ListViewItem item ||
                item.Content is not Row row) return;
            roster.SelectedItem = row;
            menu.Tag = row.Entry.Fingerprint;
            roster.ContextMenu = menu;
        };
        var sources = new Dictionary<string,LiveReceiver.Viewer>();
        var temporary = new Dictionary<string,string>();
        var buttons = new WrapPanel();
        foreach (var (title, action) in new[] { ("登録","register"), ("承認","approve"), ("承認停止","disconnect"),
            ("仮想閲覧者作成","test"), ("拒否","reject"), ("拒否リスト管理","list") })
        {
            var button = new Button { Content = title };
            if (action is "test" or "reject")
            {
                button.Margin = new Thickness(26,4,4,4);
                menu.Items.Add(new Separator { Margin = new Thickness(6,8,6,8) });
            }
            buttons.Children.Add(button);
            var option = new MenuItem { Header = title };
            menu.Items.Add(option);
            option.Click += (_,_) =>
            {
                if (finished || managing || selected is not { } target || target.Fingerprint != menu.Tag as string) return;
                if (action == "register")
                {
                    if (target.State is not ("unknown" or "pending" or "approved")) { result.Text = "拒否中・失効済みの鍵は登録できません。"; return; }
                    var name = AskRegistrationName(target);
                    if (name == null || finished) return;
                    if (selected?.Code != target.Code || selected.Fingerprint != target.Fingerprint || selected.State != target.State)
                    {
                        result.Text = "対象の申請が変わりました。行を選び直してください。";
                        return;
                    }
                    alias.Text = name;
                }
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            button.Click += async (_,_) =>
            {
                if (finished || managing) return;
                if (action == "test") { ShowTestViewer(endpoint); return; }
                if (action == "list")
                {
                    if (LoadBlacklist == null) return;
                    managing = true;
                    try
                    {
                        var keys = await LoadBlacklist();
                        foreach (Row row in roster.Items)
                            if (row.State == StateName("banned")) sources[row.Entry.Fingerprint] = row.Entry;
                        if (!finished && keys != null) ShowBlacklist(viewers, keys, manage, () => finished, temporary, sources);
                    }
                    catch (Exception) { result.Text = "拒否リストを取得できません。"; }
                    finally { managing = false; }
                    return;
                }
                if (selected is not { } v) return;
                if (action == "register" && alias.IsReadOnly) { result.Text = "拒否中・失効済みの鍵は登録できません。"; return; }
                var name = action == "register" ? alias.Text.Trim() : v.Name;
                bool combined = action == "approve" && v.State == "unknown";
                if (combined)
                {
                    var entered = AskRegistrationName(v);
                    if (entered == null || finished) return;
                    if (selected?.Code != v.Code || selected.Fingerprint != v.Fingerprint || selected.State != "unknown")
                    {
                        result.Text = "対象の申請が変わりました。行を選び直してください。";
                        return;
                    }
                    name = entered;
                }
                if (action == "register" && name.Length == 0) { result.Text = "登録名を入力してください。"; return; }
                var warning = action switch {
                    "register" when v.State != "unknown" => $"登録名を「{v.Name}」から「{name}」に変更します。承認状態は変わりません。",
                    "register" => "この鍵と登録名を関連付けます。閲覧には別途、承認が必要です。",
                    "approve" when combined => "この登録名で鍵を登録し、今回の共有で公開内容の閲覧とチャットを許可します。",
                    "approve" => "今回の共有に限り、公開内容の閲覧とチャットの送受信を許可します。",
                    "disconnect" => "この閲覧者を承認待ちに戻します。再承認するまで画面の取得とチャットの送受信が止まります。",
                    _ => "この共有の終了まで拒否します。"
                };
                if (MessageBox.Show(viewers, $"{v.Code}  {name}\nSHA-256  {v.Fingerprint}\n\n{warning}",
                    title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || finished) return;
                managing = true;
                try
                {
                    var operation = combined ? "registerApprove" : action;
                    bool ok = await manage(new(v.Fingerprint, operation, name, testFingerprints.Contains(v.Fingerprint)));
                    if (ok && (combined || action == "register") && selected?.Fingerprint == v.Fingerprint)
                        alias.Text = name;
                    if (ok && action == "reject")
                    {
                        temporary[v.Fingerprint] = v.Name;
                        sources[v.Fingerprint] = v;
                    }
                    result.Text = ok ? $"{v.Code} • {title} を反映しました" : "変更できません。状態と登録名を確認してください。";
                }
                catch (Exception) { result.Text = "操作の完了を確認できません。状態を確認し、必要なら共有停止してください。"; }
                finally { managing = false; }
            };
        }
        bottom.Children.Add(buttons);
        bottom.Children.Add(result);
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(roster);
        viewers.Content = layout;
    }

    public Func<Task<Dictionary<string,string>?>>? LoadBlacklist;

    internal static void ShowBlacklist(Window owner, Dictionary<string,string> keys, Func<LiveReceiver.Decision,Task<bool>> manage, Func<bool> ended,
        Dictionary<string,string>? temporary = null, Dictionary<string,LiveReceiver.Viewer>? sources = null)
    {
        var dialog = Panel("拒否リスト管理", 880, 440);
        dialog.Owner = owner;
        dialog.ShowActivated = true;
        var body = new DockPanel { Margin = new Thickness(14) };
        var note = Label("今回のみは共有終了時に解除されます。ブラックリストはこの配信者 PC に保存されます。");
        DockPanel.SetDock(note, Dock.Top);
        body.Children.Add(note);
        var remove = new Button { Content = "拒否を解除", IsEnabled = false };
        var promote = new Button { Content = "ブラックリストに登録", IsEnabled = false };
        var actions = new WrapPanel();
        if (temporary != null) actions.Children.Add(promote);
        actions.Children.Add(remove);
        var revoke = new Button { Content = "鍵を失効", IsEnabled = false, Margin = new Thickness(30,4,4,4),
            ToolTip = "ブラックリストの鍵だけが対象です。失効は取り消せません。" };
        actions.Children.Add(revoke);
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(actions);
        var list = new ListBox { Background = Brushes.MidnightBlue, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        string Info(string key)
        {
            static string Value(string? s) => string.IsNullOrEmpty(s) ? "—" : s;
            var v = sources?.GetValueOrDefault(key);
            return $"接続元 IP  {Value(v?.Address)}    ログイン名（参考）  {Value(v?.Login)}    申告名  {Value(v?.Label)}";
        }
        body.Children.Add(list);
        void Refresh()
        {
            list.Items.Clear();
            void AddEntries(Dictionary<string,string> entries, string scope)
            {
                foreach (var pair in entries.OrderBy(x => x.Value))
                {
                    var item = new ListBoxItem { Tag = pair.Key, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Margin = new Thickness(1,2,1,2), Padding = new Thickness(0) };
                    var normal = list.Items.Count % 2 == 0 ? "#192D42" : "#263F57";
                    var card = new Border { Padding = new Thickness(10,7,10,7), Child = new TextBlock {
                        Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
                        Text = $"【{scope}】 {(pair.Value.Length == 0 ? "未登録" : pair.Value)}\n{Info(pair.Key)}\nSHA-256  {pair.Key}" } };
                    void Paint() => card.Background = (Brush)new BrushConverter().ConvertFromString(
                        item.IsSelected ? "#075C91" : item.IsMouseOver ? "#365571" : normal)!;
                    item.Selected += (_,_) => Paint();
                    item.Unselected += (_,_) => Paint();
                    item.MouseEnter += (_,_) => Paint();
                    item.MouseLeave += (_,_) => Paint();
                    Paint();
                    item.Content = card;
                    list.Items.Add(item);
                }
            }
            if (temporary != null) AddEntries(temporary, "今回のみ");
            AddEntries(keys, "ブラックリスト");
            if (list.Items.Count == 0) note.Text = "拒否中の鍵はありません。";
        }
        Refresh();
        list.SelectionChanged += (_,_) =>
        {
            remove.IsEnabled = list.SelectedItem != null;
            var id = (list.SelectedItem as ListBoxItem)?.Tag as string;
            promote.IsEnabled = id != null && temporary?.ContainsKey(id) == true;
            revoke.IsEnabled = id != null && keys.ContainsKey(id) && !promote.IsEnabled;
            remove.Content = promote.IsEnabled ? (temporary![id!].Length == 0 ? "登録待ちに戻す" : "承認待ちに戻す") : "ブラックリストから解除";
        };
        dialog.Closing += (_, e) => { if (!ended() && !list.IsEnabled) e.Cancel = true; };
        remove.Click += async (_,_) => await Change(false);
        promote.Click += async (_,_) => await Change(true);
        revoke.Click += async (_,_) => await Change(false, invalidate: true);
        async Task Change(bool persist, bool invalidate = false)
        {
            if (ended() || !list.IsEnabled || list.SelectedItem is not ListBoxItem { Tag: string key } item) return;
            bool once = temporary?.ContainsKey(key) == true;
            if (persist && !once) return;
            if (invalidate && (once || !keys.ContainsKey(key))) return;
            var question = invalidate ? $"登録名「{keys[key]}」の鍵を失効しますか？\nこの操作は取り消せません。再参加には新しい鍵が必要です。" : persist ? "次回以降も解除するまで拒否しますか？" : "拒否を解除しますか？ 閲覧には再承認が必要です。";
            if (MessageBox.Show(dialog, $"{Info(key)}\nSHA-256  {key}\n{question}", "拒否リスト管理",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || ended()) return;
            list.IsEnabled = actions.IsEnabled = false;
            try
            {
                if (!await manage(new(key, invalidate ? "revoke" : persist ? "ban" : once ? "restore" : "unban")))
                {
                    note.Text = "変更できません。閲覧者の空き枠、Receiver の版と拒否状態を確認してください。";
                    return;
                }
                if (persist) keys[key] = temporary![key];
                else keys.Remove(key);
                temporary?.Remove(key);
                note.Text = invalidate ? "鍵を失効しました。" : persist ? "ブラックリストに登録しました。" : "拒否を解除しました。閲覧は未承認です。";
                Refresh();
            }
            catch (Exception) { note.Text = "変更結果を確認できません。一覧を開き直してください。"; }
            finally { list.IsEnabled = actions.IsEnabled = true; }
        }
        dialog.Content = body;
        dialog.ShowDialog();
    }

    string? AskRegistrationName(LiveReceiver.Viewer target)
    {
        var dialog = Panel("閲覧者の登録", 650, 280);
        dialog.Owner = viewers;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        dialog.ShowActivated = true;
        dialog.SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(Label($"{target.Code} の登録名を入力してください。"));
        var key = Label($"SHA-256  {target.Fingerprint}");
        key.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(key);
        var input = new TextBox { Text = alias.Text, MaxLength = 40, FontSize = 16,
            Margin = new Thickness(0,10,0,6), Padding = new Thickness(9,6,9,6) };
        body.Children.Add(input);
        body.Children.Add(Label("40文字以内。英数字・日本語・空白・ . _ - が使えます。"));
        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,14,0,0) };
        var next = new Button { Content = "確認へ", IsDefault = true };
        void Validate() => next.IsEnabled = input.Text.Trim().Length > 0 &&
            input.Text.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c));
        input.TextChanged += (_,_) => Validate();
        Validate();
        next.Click += (_,_) => dialog.DialogResult = true;
        actions.Children.Add(next);
        actions.Children.Add(new Button { Content = "キャンセル", IsCancel = true });
        body.Children.Add(actions);
        dialog.Content = body;
        dialog.ContentRendered += (_,_) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    void Describe()
    {
        if (selected is not { } v)
        {
            alias.IsReadOnly = true;
            detail.Text = "行を選択して鍵を照合してください。";
            return;
        }
        alias.IsReadOnly = v.State is not ("unknown" or "pending" or "approved");
        detail.Text = $"{v.Code}   {StateName(v.State)}   ログイン名（参考） {v.Login}   通常 {v.Tail} 回   SSE {v.Events} 回\nSHA-256  {v.Fingerprint}";
    }

    void UpdateRoster(LiveReceiver.Activity activity)
    {
        var entries = activity.Viewers ?? [];
        int waiting = entries.Count(v => v.State is "unknown" or "pending");
        requests.Content = waiting == 0 ? "閲覧者管理" : $"閲覧者管理（登録・承認待ち {waiting}）";
        summary.Text = $"登録・承認待ち {waiting}    接続元 {entries.Length} / 32    署名認証失敗 {activity.Failures}";
        summary.Foreground = waiting > 0 ? Brushes.Gold : Light;
        var rows = entries.Select(v => new Row(v.Code, StateName(v.State), v.Name, v.Label, v.Address,
            v.RequestedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "—",
            v.ApprovedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "—",
            v.Tail + v.Events == 0 ? "—" : v.Last.ToLocalTime().ToString("HH:mm:ss"),
            v.Tail + v.Events, v.Active, v.Fingerprint[..12], v)).ToArray();
        refreshing = true;
        var current = rows.FirstOrDefault(r => r.Entry.Fingerprint == selected?.Fingerprint);
        roster.ItemsSource = rows;
        roster.SelectedItem = current;
        selected = current?.Entry;
        refreshing = false;
        Describe();
    }
}
