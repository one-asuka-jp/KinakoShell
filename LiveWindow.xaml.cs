using System.Net.Http.Json;
using System.Windows;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace KinakoShell;

public partial class LiveWindow : Window
{
    public LiveWindow()
    {
        InitializeComponent();
        LoadRoot();
        LogSession.Unchecked += (_,_) => { LogRaw.IsChecked = false; LogScreen.IsChecked = false; };
        if (Masks.Managing)
        {
            Review.IsChecked = true;
            Review.IsEnabled = false;
            Review.Content = "マスク管理中は閲覧禁止で開始します";
        }
        LoadHistory();
        LocalMode.Checked += (_,_) => RefreshHistory();
        RemoteMode.Checked += (_,_) => RefreshHistory();
        HostBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new System.Windows.Controls.TextChangedEventHandler((sender, args) =>
            {
                Secret.Clear();
                if (args.OriginalSource is System.Windows.Controls.TextBox box)
                    SetPorts(FindHost(box.Text));
            }), true);
        WriteBox.TextChanged += (_,_) => Secret.Clear();
    }
    private async void DetectHost(object sender, RoutedEventArgs e)
    {
        Detect.IsHitTestVisible = false;
        Detect.Content = "確認中…";
        var original = HostBox.Text;
        try
        {
            var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Tailscale", "tailscale.exe");
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path, "status --json")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            }) ?? throw new InvalidOperationException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string json;
            try
            {
                json = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                throw;
            }
            if (process.ExitCode != 0) throw new InvalidOperationException();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var dns = doc.RootElement.GetProperty("Self").GetProperty("DNSName").GetString()?.Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(dns) || !dns.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException();
            if (IsVisible && LocalMode.IsChecked == true && HostBox.Text == original) HostBox.Text = dns.ToLowerInvariant();
        }
        catch (Exception)
        {
            if (IsVisible) MessageBox.Show(this, "自端末の DNS 名を取得できません。Tailscale のインストールと接続を確認するか、手入力してください。");
        }
        finally { Detect.Content = "自端末を自動入力"; Detect.IsHitTestVisible = true; }
    }

    public bool IncludeRaw => LogSession.IsChecked == true && LogRaw.IsChecked == true;
    public int Minutes { get; private set; }
    private void Accept(object sender, RoutedEventArgs e)
    {
        var dns = HostBox.Text.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(dns, @"^[a-z0-9-]+\.[a-z0-9-]+\.ts\.net$") ||
            (RemoteMode.IsChecked == true && (Secret.Password.Length != 64 || !Secret.Password.All(Uri.IsHexDigit))))
        {
            MessageBox.Show(this, "DNS 名と、Ubuntu 利用時は64桁の16進キーを確認してください。");
            return;
        }
        static bool ParsePort(string text, out int port) =>
            int.TryParse(text.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out port)
            && port is >= 1 and <= 65535 and not 18741 and not 18742;
        if (!ParsePort(ReadBox.Text, out var readPort) || !ParsePort(RemoteMode.IsChecked == true ? WriteBox.Text : "18744", out var writePort)
            || (RemoteMode.IsChecked == true && readPort == writePort))
        {
            MessageBox.Show(this, "ポートは 1～65535 の整数で指定してください。18741・18742 は内部用です。Ubuntu では別々の番号を使用してください。");
            return;
        }
        ReadPort = readPort;
        WritePort = writePort;
        if (!int.TryParse(MinutesBox.Text, out int minutes) || !LiveReceiver.ValidMinutes(minutes))
        {
            MessageBox.Show(this, "配信上限は6～1440分の整数で指定してください。");
            MinutesBox.Focus();
            return;
        }
        if (IncludeRaw && MessageBox.Show(this,
            "閲覧禁止中の出力や編集途中の秘密情報も平文で保存します。未加工ログを有効にしますか？",
            "未加工ログの確認", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Minutes = minutes;
        DialogResult = true;
    }
}

public partial class MainWindow
{
    private CancellationTokenSource? live;
    private void OpenMasks(object sender, RoutedEventArgs args) => Masks.Open(this);
    private readonly StringBuilder recent = new();
    private bool collecting, clipped;
    string liveGeneration = "";
    private void ChangeLiveMode(object sender, RoutedEventArgs e) => panels?.SwitchMode(this);
    private void ClearRecent() => ClearRecent(false);
    private void ClearRecent(bool initial)
    {
        recent.Clear();
        clipped = false;
        if (liveGeneration == "" && !collecting) return;
        liveGeneration = collecting ? Guid.NewGuid().ToString("N") : "";
        Post((panels?.Full == false ? "review" : "live") + (initial ? "Start" : "Reset"), liveGeneration);
    }
    private TaskCompletionSource? liveFinished;
    private LivePanels? panels;

    private Action<string>? logOutput;
    private void Capture(string data)
    {
        if (!collecting) return;
        logOutput?.Invoke(data);
    }

    private void StopLive()
    {
        collecting = false;
        ClearRecent();
        live?.Cancel();
        panels?.Finish();
    }

    private async void ToggleLive(object sender, RoutedEventArgs e)
    {
        if (live != null) { StopLive(); return; }
        if (session == null) { Status.Text = "先に端末を起動してください。"; return; }
        if (!Masks.Ready(this)) return;
        var source = session;
        var dialog = new LiveWindow { Owner = this };
        if (dialog.ShowDialog() != true || source != session) return;

        SessionLog? log = null;
        bool logFailed = false;
        string MaskText(string message) => LiveMask.Filter(message,
            Masks.Items.Where(x => x.Kind != MaskKind.Prefix)
                .SelectMany(x => x.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(v => v.TrimEnd('\r')).Append(x.Value)),
            Masks.Items.Where(x => x.Kind == MaskKind.Prefix).Select(x => x.Value));
        void Record(Action<SessionLog> action)
        {
            if (log == null) return;
            try { action(log); }
            catch (Exception)
            {
                logFailed = true;
                panels?.LogError();
                Status.Text = "ログ保存失敗・記録を停止しました";
                try { log.Dispose(); } catch (Exception) { }
                log = null;
            }
        }

        var host = dialog.HostBox.Text.Trim().ToLowerInvariant();
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        int minutes = dialog.Minutes;
        using var cancel = new CancellationTokenSource();
        Window? reminder = null;
        bool prompted = false, extend = false;
        int? requestedMinutes = null;
        liveFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        live = cancel;
        approvedCount = 0;
        ShowAccess("準備中");
        ShowSharing(true);
        LiveButton.Content = "中止";
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(3) };
        LiveReceiver? local = null;
        bool started = false;
        PublisherLedger? ledger = null;
        async Task<bool> Manage(LiveReceiver.Decision decision)
        {
            if (ledger == null || cancel.IsCancellationRequested) return false;
            bool restrict = decision.Action is "ban" or "revoke";
            try
            {
                // A failed synchronization must never silently undo a local restriction.
                if (restrict) ledger.Record(decision);
                bool ok;
                if (local != null) ok = local.Manage(id, decision);
                else
                {
                    using var response = await client.PostAsJsonAsync($"https://{host}:{dialog.WritePort}/v4/manage", decision, cancel.Token);
                    ok = response.StatusCode == System.Net.HttpStatusCode.NoContent;
                }
                if (cancel.IsCancellationRequested) return false;
                if (!ok && restrict) throw new InvalidOperationException("制限の同期に失敗しました。");
                if (ok && !restrict) ledger.Record(decision, decision.Test);
                return ok;
            }
            catch
            {
                if (live == cancel)
                {
                    Status.Text = "台帳の保存または同期を確認できないため共有停止";
                    cancel.Cancel();
                }
                throw;
            }
        }
        async Task<LiveReceiver.Activity> Send(HttpMethod method, string? value, CancellationToken ct, string route = "v4/session")
        {
            using var request = new HttpRequestMessage(method, $"https://{host}:{dialog.WritePort}/{route}");
            if (value != null) request.Content = new StringContent(value, Encoding.UTF8);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} (Ubuntu Receiver 0.4.1 が必要です)", null, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<LiveReceiver.Activity>(ct)
                ?? throw new InvalidOperationException("Receiver 応答が空です");
        }
        try
        {
            ledger = new PublisherLedger();
            if (dialog.LocalMode.IsChecked == true)
            {
                local = await LiveReceiver.OpenLocalAsync(cancel.Token);
                started = local.Start(id, minutes, ledger.Snapshot());
            }
            else
            {
                client.DefaultRequestHeaders.Authorization = new("Bearer", dialog.Secret.Password);
                dialog.Secret.Clear();
                client.DefaultRequestHeaders.Add("X-Session", id);
                var root = $"https://{host}:{dialog.WritePort}/v6";
                using var legacy = await client.GetAsync(root + "/legacy", cancel.Token);
                if (!legacy.IsSuccessStatusCode) throw new InvalidOperationException("旧台帳の取得失敗。Receiver 0.4.1 と書き込みキーを確認してください。");
                var keys = await legacy.Content.ReadFromJsonAsync<Dictionary<string,LiveReceiver.Registration>>(cancel.Token);
                ledger.Import(root, keys ?? throw new InvalidOperationException("旧台帳の応答が空です。"));
                using var sync = await client.PostAsJsonAsync($"{root}/start?minutes={minutes}", ledger.Snapshot(), cancel.Token);
                sync.EnsureSuccessStatusCode();
                started = true;
            }
            cancel.Token.ThrowIfCancellationRequested();
            if (!started) throw new InvalidOperationException();
            cancel.CancelAfter(TimeSpan.FromMinutes(minutes));
            bool events = dialog.LogSession.IsChecked == true;
            bool masked = dialog.LogMasked.IsChecked == true;
            bool raw = dialog.IncludeRaw;
            bool screen = events && dialog.LogScreen.IsChecked == true;
            if (events || masked)
            {
                try
                {
                    log = SessionLog.Start(dialog.LogRoot.Text, DateTime.Now, screen, masked, MaskText, events, raw);
                    log.Write("共有開始", new { minutes, shell = MaskText(activeShell), screen, masked, raw });
                    if (raw) logOutput = data => Record(l => l.ConsoleOutput(data));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "ログを作成できないため共有を終了します。保存先の権限と空き容量を確認してください。\n" + ex.Message);
                    return;
                }
            }
            panels = new LivePanels(host, dialog.ReadPort, dialog.WritePort, id, local != null, StopLive, Masks.Managing || dialog.Review.IsChecked == true, ClearRecent,
                ShowAccess, Manage);
            panels.LoadBlacklist = () => Task.FromResult<Dictionary<string,string>?>(ledger.Banned());
            LiveButton.Content = "共有停止";
            Masks.Sharing = true;
            panels.TimeRequested += value =>
            {
                reminder?.Close();
                extend = false;
                requestedMinutes = value;
            };
            panels.ShowLog(events, masked, raw);
            panels.DraftDiscarded += () => Record(l => l.Write("随時確認の記録範囲を破棄"));
            if (events) panels.MaskAudit += (action, count) => Record(l => l.Audit(action, count));
            panels.Protect += command => Post(command);
            panels.ModeChanged += (caption, enabled) =>
            {
                SwitchLiveMode.Content = caption;
                SwitchLiveMode.IsEnabled = enabled;
            };
            SwitchLiveMode.Visibility = Visibility.Visible;
            panels.Show();
            var chat = new ChatPane(async message =>
            {
                if (cancel.IsCancellationRequested) return 423;
                try { Masks.VerifyStore(); } catch (System.IO.IOException) { return 423; }
                var safe = MaskText(message);
                if (safe != message) Record(l => l.Audit("チャット送信前の自動マスク", 1));
                if (local != null) return local.PostChat(id, safe);
                using var body = new StringContent(safe, Encoding.UTF8);
                using var reply = await client.PostAsync($"https://{host}:{dialog.WritePort}/v4/chat", body, cancel.Token);
                return (int)reply.StatusCode;
            }, text => InsertIntoShell(this, text, false));
            ChatSlot.Content = chat;
            ChatSlot.Visibility = Visibility.Visible;
            collecting = true;
            ClearRecent(initial: !panels.Full || dialog.ExcludePrevious.IsChecked == false);
            Status.Text = dialog.RememberHost() ? "ライブ共有中" : "ライブ共有中（履歴の保存に失敗）";
            View.Focus();
            while (true)
            {
                cancel.Token.ThrowIfCancellationRequested();
                if (extend || requestedMinutes.HasValue)
                {
                    bool replace = requestedMinutes.HasValue;
                    int duration = requestedMinutes ?? minutes;
                    requestedMinutes = null;
                    extend = false;
                    if (local != null && !local.ChangeTime(id, duration, replace)) break;
                    string operation = replace ? "remaining" : "extend";
                    LiveReceiver.Activity updated;
                    try
                    {
                        updated = local?.Stats() ?? await Send(HttpMethod.Post, null, cancel.Token,
                            $"v5/{operation}?minutes={duration}");
                    }
                    catch (HttpRequestException ex) when (replace && ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        panels.TimeResult("変更できません。Ubuntu Receiver を 0.4.1 に更新してください。");
                        continue;
                    }
                    cancel.Token.ThrowIfCancellationRequested();
                    cancel.CancelAfter(TimeSpan.FromSeconds(updated.Seconds));
                    prompted = updated.Seconds <= 300;
                    if (replace) panels.TimeResult($"残り時間を{duration}分に変更しました。");
                    Record(l => l.Write(replace ? "残り配信時間変更" : "配信延長", duration));
                }
                Masks.VerifyStore();
                var version = panels.Version;
                var snapshot = panels.Snapshot(recent.ToString(), clipped);
                var value = panels.Payload(snapshot);
                // Both modes retain their published value until explicitly replaced or locked.
                LiveReceiver.Activity activity;
                if (local != null)
                {
                    if (!local.Update(id, value ?? "", value == null)) break;
                    activity = local.Stats();
                }
                else activity = await Send(value == null ? HttpMethod.Patch : HttpMethod.Put, value, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                if (!requestedMinutes.HasValue && !prompted && activity.Seconds is > 0 and <= 300)
                {
                    prompted = true;
                    reminder = panels.ShowReminder(minutes, () => extend = true);
                    reminder.Closed += (_,_) => reminder = null;
                }
                Record(l => l.Observe(activity, activity.ReviewClosed ? null : value));
                if (panels.Version != version) continue;
                chat.Refresh(activity.Chat);
                approvedCount = activity.Viewers?.Count(v => v.State == "approved") ?? 0;
                panels.Accepted(snapshot, activity);
                for (int tick = 0; tick < 10 && !requestedMinutes.HasValue && !extend && version == panels.Version; tick++)
                    await Task.Delay(100, cancel.Token);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (LiveReceiver.PortBusy(ex))
        {
            Status.Text = "18741 使用中・共有未開始";
            MessageBox.Show(this, "ポート 18741 が使用中です。別の KinakoShell で共有中の場合は、その画面で共有を停止してから再試行してください。", "ライブ共有");
        }
        catch (Exception ex) { Status.Text = "ライブ共有エラー " + ex.Message; }
        finally
        {
            reminder?.Close();
            logOutput = null;
            ChatSlot.Visibility = Visibility.Collapsed;
            ChatSlot.Content = null;
            collecting = false;
            ClearRecent();
            panels?.Finish();
            SwitchLiveMode.Visibility = Visibility.Collapsed;
            SwitchLiveMode.IsEnabled = false;
            panels = null;
            LiveButton.IsEnabled = false;
            LiveButton.Content = "停止中";
            ShowAccess("停止中");
            bool stopped = true;
            if (Status.Text == "ライブ共有中") Status.Text = "ライブ共有を終了しました";
            try
            {
                if (started && log?.HasEvents == true)
                {
                    try
                    {
                        var final = local?.Stats() ?? await Send(HttpMethod.Patch, null, CancellationToken.None);
                        Record(l => l.Observe(final, null, final: true));
                    }
                    catch (Exception) { Record(l => l.Write("終了直前の取得失敗")); }
                }
                if (local != null) { local.Stop(id); await local.DisposeAsync(); }
                else if (started) await Send(HttpMethod.Delete, null, CancellationToken.None);
            }
            catch when (local != null) { stopped = false; Status.Text = "内蔵Receiverの終了に失敗しました。"; }
            catch { stopped = false; Status.Text = "停止応答なし。Receiver は最終更新から10秒で失効します。"; }
            Record(l =>
            {
                l.Write(started ? "共有終了" : "共有未開始");
                l.Dispose();
            });
            if (logFailed) Status.Text += "（ログ保存失敗）";
            Masks.Sharing = false;
            ledger?.Dispose();
            live = null;
            liveFinished.TrySetResult();
            liveFinished = null;
            LiveButton.IsEnabled = true;
            ShowSharing(false);
            ShowAccess(stopped ? "オフ" : "停止未確認");
        }
    }
}
