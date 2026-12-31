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
    record Row(string Code, string State, string Name, string Label, string Address, string Last,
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
            ("ID","Code",62),("状態","State",82),("登録名","Name",130),("申告名","Label",118),
            ("接続元 IP","Address",132),("最終取得","Last",92),("取得","Reads",55),("SSE","Active",48),("鍵指紋","ShortKey",130) })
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
        bottom.Children.Add(Label("初回の登録名（英数字・日本語・空白・ . _ - で40文字以内）"));
        bottom.Children.Add(alias);
        var buttons = new WrapPanel();
        foreach (var (title, action) in new[] { ("新規登録","register"), ("今回承認","approve"), ("今回拒否","reject"),
            ("強制切断","disconnect"), ("アクセス禁止","ban"), ("禁止解除","unban"), ("鍵を失効","revoke") })
        {
            var button = new Button { Content = title };
            buttons.Children.Add(button);
            button.Click += async (_,_) =>
            {
                if (managing || selected is not { } v) return;
                var name = v.Name.Length == 0 ? alias.Text.Trim() : v.Name;
                if (action == "register" && name.Length == 0) { result.Text = "登録名を入力してください。"; return; }
                var warning = action switch {
                    "register" => "この鍵と登録名を関連付けます。閲覧には別途、今回承認が必要です。",
                    "approve" => "今回の共有で公開中の内容を取得できるようになります。",
                    "revoke" => "この Receiver では取り消せません。再登録には新しい鍵が必要です。",
                    "ban" => "この Receiver で禁止解除するまで使用できません。",
                    "disconnect" => "配信を終了し、再承認が必要になります。",
                    "unban" => "禁止を解除し、承認待ちに戻します。",
                    _ => "この共有の終了まで拒否します。"
                };
                if (MessageBox.Show(viewers, $"{v.Code}  {name}\nSHA-256  {v.Fingerprint}\n\n{warning}",
                    title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || finished) return;
                managing = true;
                try
                {
                    bool ok = await manage(new(v.Fingerprint, action, name));
                    result.Text = ok ? $"{v.Code} • {title} を反映しました" : "変更できません。状態と登録名を確認してください。";
                }
                catch (Exception) { result.Text = "操作の完了を確認できません。状態を確認し、必要なら共有停止してください。"; }
                finally { managing = false; }
            };
        }
        var test = new Button { Content = "仮想閲覧者作成", Margin = new Thickness(14,4,4,4) };
        test.Click += (_, _) => ShowTestViewer(endpoint);
        buttons.Children.Add(test);
        bottom.Children.Add(buttons);
        bottom.Children.Add(result);
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(roster);
        viewers.Content = layout;
    }

    void Describe()
    {
        if (selected is not { } v)
        {
            alias.IsReadOnly = true;
            detail.Text = "行を選択して鍵を照合してください。";
            return;
        }
        alias.IsReadOnly = v.State != "unknown" || v.Name.Length != 0;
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
