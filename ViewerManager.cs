using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace KinakoShell;

internal sealed partial class LivePanels
{
    public ChatColors Colors { get; } = new();
    readonly ListView roster = new() { SelectionMode = SelectionMode.Single };
    readonly TextBlock summary = Label(Ui.Get("WaitingForViewerRequests"));
    readonly TextBlock detail = Label(Ui.Get("SelectARowToVerifyThe"));
    readonly TextBox alias = new()
    {
        BorderThickness = new Thickness(1),
        FontSize = 16, Padding = new Thickness(10,6,10,6), MaxLength = 40,
        IsReadOnly = true, IsUndoEnabled = false, VerticalContentAlignment = VerticalAlignment.Center
    };
    readonly TextBlock result = Label("");
    readonly Button requests = new() { Content = Ui.Get("Viewers") };
    LiveReceiver.Viewer? selected;
    bool refreshing, managing;
    record Row(string Code, string State, string Name, string Label, string Address, string Requested, string Approved, string Last,
        long Reads, int Active, string ShortKey, LiveReceiver.Viewer Entry, Brush Accent);

    static string StateName(string state) => state switch
    {
        "unknown" => Ui.Get("Unregistered"), "pending" => Ui.Get("Pending"), "approved" => Ui.Get("Approved"), "rejected" => Ui.Get("Denied"),
        "banned" => Ui.Get("Blocked"), "revoked" => Ui.Get("Revoked"), _ => Ui.Get("Unknown")
    };

    void SetupManager(Func<LiveReceiver.Decision,Task<bool>> manage, string endpoint)
    {
        var layout = new DockPanel { Margin = new Thickness(14) };
        var top = new StackPanel();
        top.Children.Add(summary);
        top.Children.Add(Label(Ui.Get("OneRowPerPublicKeyNames")));
        top.Children.Add(Pin(viewers));
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        var grid = new GridView();
        foreach (var (title, prop, width) in new[] {
            ("ID","Code",62),(Ui.Get("Status"),"State",108),(Ui.Get("RegisteredName"),"Name",130),(Ui.Get("LastRead"),"Last",92),(Ui.Get("ClaimedName"),"Label",118),
            (Ui.Get("SourceIP"),"Address",132),(Ui.Get("Requested"),"Requested",92),(Ui.Get("ApprovedAt"),"Approved",92),(Ui.Get("Reads"),"Reads",55),("SSE","Active",48),(Ui.Get("Fingerprint"),"ShortKey",130) })
            grid.Columns.Add(new GridViewColumn { Header = title, Width = width, DisplayMemberBinding = new System.Windows.Data.Binding(prop) });
        grid.Columns[0].DisplayMemberBinding = null;
        grid.Columns[0].CellTemplate = (DataTemplate)Application.Current.FindResource("ChatViewerId");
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
        bottom.Children.Add(Label(Ui.Get("RegisteredNameUpToLettersDigits")));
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
        foreach (var (title, action) in new[] { (Ui.Get("Register"),"register"), (Ui.Get("Approve"),"approve"), (Ui.Get("Suspend"),"disconnect"),
            (Ui.Get("AddTestViewer"),"test"), (Ui.Get("Deny"),"reject"), (Ui.Get("DeniedViewers"),"list") })
        {
            if (action == "test" && endpoint.Length == 0) continue;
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
                    if (target.State is not ("unknown" or "pending" or "approved")) { result.Text = Ui.Get("CannotRegisterDeniedOrRevokedKeys"); return; }
                    var name = AskRegistrationName(target);
                    if (name == null || finished) return;
                    if (selected?.Code != target.Code || selected.Fingerprint != target.Fingerprint || selected.State != target.State)
                    {
                        result.Text = Ui.Get("RequestChangedSelectTheRowAgain");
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
                            if (row.Entry.State == "banned") sources[row.Entry.Fingerprint] = row.Entry;
                        if (!finished && keys != null) ShowBlacklist(viewers, keys, manage, () => finished, temporary, sources);
                    }
                    catch (Exception) { result.Text = Ui.Get("CannotLoadDeniedViewers"); }
                    finally { managing = false; }
                    return;
                }
                if (selected is not { } v) return;
                if (action == "register" && alias.IsReadOnly) { result.Text = Ui.Get("CannotRegisterDeniedOrRevokedKeys"); return; }
                var name = action == "register" ? alias.Text.Trim() : v.Name;
                bool combined = action == "approve" && v.State == "unknown";
                if (combined)
                {
                    var entered = AskRegistrationName(v);
                    if (entered == null || finished) return;
                    if (selected?.Code != v.Code || selected.Fingerprint != v.Fingerprint || selected.State != "unknown")
                    {
                        result.Text = Ui.Get("RequestChangedSelectTheRowAgain");
                        return;
                    }
                    name = entered;
                }
                if (action == "register" && name.Length == 0) { result.Text = Ui.Get("EnterARegisteredName"); return; }
                var warning = action switch {
                    "register" when v.State != "unknown" => Ui.Get("RenameToApprovalWillStayUnchanged", v.Name, name),
                    "register" => Ui.Get("AssociateThisNameWithTheKey"),
                    "approve" when combined => Ui.Get("RegisterTheKeyUnderThisName"),
                    "approve" => Ui.Get("AllowViewingPublishedContentAndUsing"),
                    "disconnect" => Ui.Get("ReturnThisViewerToPendingScreen"),
                    _ => Ui.Get("DenyAccessUntilThisSessionEnds")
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
                    result.Text = ok ? Ui.Get("Applied", v.Code, title) : Ui.Get("CannotApplyChangesCheckTheStatus");
                }
                catch (Exception) { result.Text = Ui.Get("CannotConfirmTheResultCheckThe"); }
                finally { managing = false; }
            };
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Colors.Menu(Ui.Get("ChatFrameColor"), () =>
            selected is { } v && v.Fingerprint == menu.Tag as string
                ? (v.Fingerprint, !v.Test && !testFingerprints.Contains(v.Fingerprint) && v.State is ("approved" or "pending")) : null));
        menu.Items.Add(Colors.Menu(Ui.Get("HostFrameColor"), () => ("HOST",true)));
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
        var dialog = Panel(Ui.Get("DeniedViewers"), 880, 440);
        dialog.Owner = owner;
        dialog.ShowActivated = true;
        var body = new DockPanel { Margin = new Thickness(14) };
        var note = Label(Ui.Get("SessionDenialsExpireWhenSharingEnds"));
        DockPanel.SetDock(note, Dock.Top);
        body.Children.Add(note);
        var remove = new Button { Content = Ui.Get("RemoveDenial"), IsEnabled = false };
        var promote = new Button { Content = Ui.Get("AddToBlacklist"), IsEnabled = false };
        var actions = new WrapPanel();
        if (temporary != null) actions.Children.Add(promote);
        actions.Children.Add(remove);
        var revoke = new Button { Content = Ui.Get("RevokeKey"), IsEnabled = false, Margin = new Thickness(30,4,4,4),
            ToolTip = Ui.Get("OnlyBlacklistedKeysCanBeRevoked") };
        actions.Children.Add(revoke);
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(actions);
        var list = new ListBox { Background = Brushes.MidnightBlue, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        static string DisplayName(string value) => value.Length == 0 ? Ui.Get("UnregisteredAlt") : value;
        string Info(string key)
        {
            static string Value(string? s) => string.IsNullOrEmpty(s) ? "—" : s;
            var v = sources?.GetValueOrDefault(key);
            return Ui.Get("SourceIPLoginUnverifiedClaimedName", Value(v?.Address), Value(v?.Login), Value(v?.Label));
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
                        Text = $"【{scope}】 {DisplayName(pair.Value)}\n{Info(pair.Key)}\nSHA-256  {pair.Key}" } };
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
            if (temporary != null) AddEntries(temporary, Ui.Get("ThisSession"));
            AddEntries(keys, Ui.Get("Blacklist"));
            if (list.Items.Count == 0) note.Text = Ui.Get("NoDeniedKeys");
        }
        Refresh();
        list.SelectionChanged += (_,_) =>
        {
            remove.IsEnabled = list.SelectedItem != null;
            var id = (list.SelectedItem as ListBoxItem)?.Tag as string;
            promote.IsEnabled = id != null && temporary?.ContainsKey(id) == true;
            revoke.IsEnabled = id != null && keys.ContainsKey(id) && !promote.IsEnabled;
            remove.Content = promote.IsEnabled ? (temporary![id!].Length == 0 ? Ui.Get("RestoreRequest") : Ui.Get("ReturnToPending")) : Ui.Get("RemoveFromBlacklist");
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
            var question = invalidate ? Ui.Get("RevokeTheKeyForThisCannot", keys[key]) : persist ? Ui.Get("BlockThisKeyAcrossSessionsUntil") : Ui.Get("RemoveThisDenialApprovalIsStill");
            if (MessageBox.Show(dialog, $"{Info(key)}\nSHA-256  {key}\n{question}", Ui.Get("DeniedViewers"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes || ended()) return;
            list.IsEnabled = actions.IsEnabled = false;
            try
            {
                if (!await manage(new(key, invalidate ? "revoke" : persist ? "ban" : once ? "restore" : "unban")))
                {
                    note.Text = Ui.Get("CannotUpdateCheckAvailableViewerSlots");
                    return;
                }
                if (persist) keys[key] = temporary![key];
                else keys.Remove(key);
                temporary?.Remove(key);
                note.Text = invalidate ? Ui.Get("KeyRevoked") : persist ? Ui.Get("AddedToBlacklist") : Ui.Get("DenialRemovedApprovalStillRequired");
                Refresh();
            }
            catch (Exception) { note.Text = Ui.Get("CannotVerifyTheChangeReopenThe"); }
            finally { list.IsEnabled = actions.IsEnabled = true; }
        }
        dialog.Content = body;
        dialog.ShowDialog();
    }

    string? AskRegistrationName(LiveReceiver.Viewer target)
    {
        var dialog = Panel(Ui.Get("RegisterViewer"), 650, 280);
        dialog.Owner = viewers;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        dialog.ShowActivated = true;
        dialog.SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(Label(Ui.Get("EnterANameFor", target.Code)));
        var key = Label($"SHA-256  {target.Fingerprint}");
        key.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(key);
        var input = new TextBox { Text = alias.Text, MaxLength = 40, FontSize = 16,
            Margin = new Thickness(0,10,0,6), Padding = new Thickness(9,6,9,6) };
        body.Children.Add(input);
        body.Children.Add(Label(Ui.Get("UpToLettersDigitsSpacesOr")));
        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,14,0,0) };
        var next = new Button { Content = Ui.Get("ReviewAlt"), IsDefault = true };
        void Validate() => next.IsEnabled = input.Text.Trim().Length > 0 &&
            input.Text.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c));
        input.TextChanged += (_,_) => Validate();
        Validate();
        next.Click += (_,_) => dialog.DialogResult = true;
        actions.Children.Add(next);
        actions.Children.Add(new Button { Content = Ui.Get("Cancel"), IsCancel = true });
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
            detail.Text = Ui.Get("SelectARowToVerifyThe");
            return;
        }
        alias.IsReadOnly = v.State is not ("unknown" or "pending" or "approved");
        detail.Text = Ui.Get("LoginUnverifiedReadsSSESHA", v.Code, StateName(v.State), v.Login, v.Tail, v.Events, v.Fingerprint);
    }

    void UpdateRoster(LiveReceiver.Activity activity)
    {
        var entries = activity.Viewers ?? [];
        int waiting = entries.Count(v => v.State is "unknown" or "pending");
        requests.Content = waiting == 0 ? Ui.Get("Viewers") : Ui.Get("ViewersPending", waiting);
        summary.Text = Ui.Get("PendingViewersSignatureFailures", waiting, entries.Length, activity.Failures);
        summary.Foreground = waiting > 0 ? Brushes.Gold : Light;
        var rows = entries.Select(v => new Row(v.Code, StateName(v.State), v.Name, v.Label, v.Address,
            v.RequestedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "—",
            v.ApprovedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "—",
            v.Tail + v.Events == 0 ? "—" : v.Last.ToLocalTime().ToString("HH:mm:ss"),
            v.Tail + v.Events, v.Active, v.Fingerprint[..12], v, Colors.Get(v.Fingerprint))).ToArray();
        refreshing = true;
        var current = rows.FirstOrDefault(r => r.Entry.Fingerprint == selected?.Fingerprint);
        roster.ItemsSource = rows;
        roster.SelectedItem = current;
        selected = current?.Entry;
        refreshing = false;
        Describe();
    }
}
