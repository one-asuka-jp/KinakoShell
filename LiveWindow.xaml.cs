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
        foreach (var option in new[] { LogSession, LogRaw, LogMasked })
        {
            option.Checked += UpdateLogSummary;
            option.Unchecked += UpdateLogSummary;
        }
        if (Masks.Managing)
        {
            Review.IsChecked = true;
            Review.IsEnabled = false;
            Review.Content = Ui.Get("SharingStartsPrivateWhileManagingMasks");
        }
        Encrypted.Checked += (_,_) => LoadPeers();
        LoadHistory();
        LocalMode.Checked += (_,_) => { Encrypted.IsChecked = false; RefreshHistory(); };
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
    sealed record PeerChoice(string Label,string Hash);

    void LoadPeers()
    {
        try
        {
            using var ledger = new PublisherLedger();
            using var key = IdentityStore.Default().Open(true);
            PublisherPin = Tunnel.Fingerprint(key);
            var choices = new List<PeerChoice> { new(Ui.Get("NewPairing"),"") };
            foreach (var (hash,entry) in ledger.Snapshot().Where(x => x.Value.Policy == "known").OrderBy(x=>x.Value.Name))
                choices.Add(new($"{entry.Name} · {hash[..12]}…",hash));
            SavedPeer.ItemsSource = choices;
            SavedPeer.SelectedIndex = 0;
        }
        catch (Exception e)
        {
            PublisherPin = "";
            MessageBox.Show(this,Ui.Get("IdentityError")+e.Message);
        }
    }

    void ChoosePeer(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var hash = (SavedPeer.SelectedItem as PeerChoice)?.Hash ?? "";
        PeerPinBox.Text = hash;
        PeerPinBox.IsReadOnly = RevokePeer.IsEnabled = hash.Length != 0;
        OneTimePeer.IsChecked = false;
        OneTimePeer.IsEnabled = hash.Length == 0;
    }

    void RevokeSaved(object sender,RoutedEventArgs e)
    {
        if (SavedPeer.SelectedItem is not PeerChoice peer || peer.Hash.Length != 64 ||
            MessageBox.Show(this,Ui.Get("PermanentRevocation",peer.Label,peer.Hash),Ui.Get("RevokeKey"),
                MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            using var ledger = new PublisherLedger();
            if (ledger.Snapshot().GetValueOrDefault(peer.Hash)?.Policy != "known") throw new InvalidOperationException(Ui.Get("CheckTheKeyStatus"));
            ledger.Record(new(peer.Hash,"ban"));
            ledger.Record(new(peer.Hash,"revoke"));
        }
        catch (Exception ex) { MessageBox.Show(this,Ui.Get("IdentityError")+ex.Message); }
        LoadPeers();
    }

    internal string PublisherPin { get; private set; } = "";

    void OpenPublisherKey(object sender, RoutedEventArgs e)
    {
        var dialog = new PublisherKeyWindow(PublisherPin) { Owner = this };
        dialog.ShowDialog();
        PublisherPin = dialog.CurrentPin;
    }

    void UpdateLogSummary(object sender, RoutedEventArgs e)
    {
        bool session = LogSession.IsChecked == true;
        bool masked = LogMasked.IsChecked == true;
        LogSummary.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            session ? "LogSessionInk" : masked ? "LogOnInk" : "LogOffInk");
        LogSummary.Text = session
            ? "※ " + Ui.Get("LogSessionEnabled") + (IncludeRaw ? " · " + Ui.Get("LogRawEnabled") : "")
            : masked ? Ui.Get("LogEnabled") : Ui.Get("LoggingOff");
    }

    private async void DetectHost(object sender, RoutedEventArgs e)
    {
        Detect.IsHitTestVisible = false;
        Detect.Content = Ui.Get("Checking");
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
            if (IsVisible) MessageBox.Show(this, Ui.Get("CannotGetThisPCSDNS"));
        }
        finally { Detect.Content = Ui.Get("UseThisPC"); Detect.IsHitTestVisible = true; }
    }

    public bool IncludeRaw => LogSession.IsChecked == true && LogRaw.IsChecked == true;
    internal string ChatName { get; private set; } = "";
    public int Minutes { get; private set; }
    private void Accept(object sender, RoutedEventArgs e)
    {
        ChatName = ChatAlias.Text.Trim();
        bool valid;
        try
        {
            valid = LiveReceiver.ValidPublisherName(ChatName) &&
                (ChatName.Length == 0 || Masks.Filter(ChatName) == ChatName);
        }
        catch
        {
            MessageBox.Show(this, Ui.Get("MaskFailed"));
            return;
        }
        if (!valid)
        {
            MessageBox.Show(this, Ui.Get("ChatPublisherHelp"));
            ChatAlias.Focus();
            return;
        }
        if (ChatName.Length == 0) ChatName = Ui.Get("Publisher");
        var dns = HostBox.Text.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(dns, @"^[a-z0-9-]+\.[a-z0-9-]+\.ts\.net$") ||
            (RemoteMode.IsChecked == true && (Secret.Password.Length != 64 || !Secret.Password.All(Uri.IsHexDigit))))
        {
            MessageBox.Show(this, Ui.Get("CheckTheDNSNameAndFor"));
            return;
        }
        static bool ParsePort(string text, out int port) =>
            int.TryParse(text.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out port)
            && port is >= 1 and <= 65535 and not 18741 and not 18742;
        if (!ParsePort(ReadBox.Text, out var readPort) || !ParsePort(RemoteMode.IsChecked == true ? WriteBox.Text : "18744", out var writePort)
            || (RemoteMode.IsChecked == true && readPort == writePort))
        {
            MessageBox.Show(this, Ui.Get("EnterPortsFromToPortsAnd"));
            return;
        }
        if (Encrypted.IsChecked == true && (RemoteMode.IsChecked != true || PublisherPin.Length != 64 ||
            PeerPinBox.Text.Trim().Length != 64 || !PeerPinBox.Text.Trim().All(Uri.IsHexDigit)))
        {
            MessageBox.Show(this, Ui.Get("PeerPin"));
            return;
        }
        ReadPort = readPort;
        WritePort = writePort;
        if (!int.TryParse(MinutesBox.Text, out int minutes) || !LiveReceiver.ValidMinutes(minutes))
        {
            MessageBox.Show(this, Ui.Get("EnterAWholeNumberOfMinutes"));
            MinutesBox.Focus();
            return;
        }
        if (IncludeRaw && MessageBox.Show(this,
            Ui.Get("RawLogsStorePrivateOutputAnd"),
            Ui.Get("ConfirmRawLogging"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Minutes = minutes;
        DialogResult = true;
    }
}

public partial class MainWindow
{
    private CancellationTokenSource? live;
    private void OpenMasks(object sender, RoutedEventArgs args) => Masks.Open(this);
    private string recent = "";
    private long frameRevision;
    private bool collecting, clipped;
    string liveGeneration = "";
    private void ChangeLiveMode(object sender, RoutedEventArgs e) => panels?.SwitchMode(this);
    private void ClearRecent() => ClearRecent(false);
    private void ClearRecent(bool initial)
    {
        recent = "";
        frameRevision++;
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
        ShowAccess(AccessMode.Stopping);
    }

    private async void ToggleLive(object sender, RoutedEventArgs e)
    {
        if (live != null) { StopLive(); return; }
        if (session == null) { Status.Text = Ui.Get("StartATerminalFirst"); return; }
        if (!Masks.Ready(this)) return;
        var source = session;
        var dialog = new LiveWindow { Owner = this };
        if (dialog.ShowDialog() != true || source != session) return;

        SessionLog? log = null;
        bool logFailed = false, showNormalEnd = false;
        string MaskText(string message) => Masks.Filter(message);
        void Record(Action<SessionLog> action)
        {
            if (log == null) return;
            try { action(log); }
            catch (Exception)
            {
                logFailed = true;
                panels?.LogError();
                Status.Text = Ui.Get("LogWriteFailedRecordingStopped");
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
        ShowAccess(AccessMode.Starting);
        ShowSharing(true);
        LiveButton.Content = Ui.Get("Abort");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(3) };
        LiveReceiver? local = null;
        Tunnel? encrypted = null;
        string pin = dialog.PeerPinBox.Text.Trim().ToUpperInvariant();
        bool started = false, remoteStartSent = false, maskFailed = false;
        PublisherLedger? ledger = null;
        async Task<bool> Manage(LiveReceiver.Decision decision)
        {
            if (ledger == null || cancel.IsCancellationRequested) return false;
            if (encrypted != null && dialog.OneTimePeer.IsChecked == true && decision.Fingerprint == pin &&
                decision.Action is "register" or "registerApprove") decision = decision with { Test = true };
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
                if (!ok && restrict) throw new InvalidOperationException(Ui.Get("CouldNotSyncRestrictions"));
                if (ok && !restrict) ledger.Record(decision, decision.Test);
                return ok;
            }
            catch
            {
                if (live == cancel)
                {
                    showNormalEnd = false;
                    Status.Text = Ui.Get("SharingStoppedBecauseLedgerStorageOr");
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
                throw new HttpRequestException(Ui.Get("HTTPUbuntuReceiverRequired", (int)response.StatusCode), null, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<LiveReceiver.Activity>(ct)
                ?? throw new InvalidOperationException(Ui.Get("EmptyReceiverResponse"));
        }
        void AbortMask()
        {
            maskFailed = true;
            showNormalEnd = false;
            ShowAccess(AccessMode.Stopping);
            cancel.Cancel();
        }
        Masks.FilterFailed += AbortMask;
        try
        {
            ledger = new PublisherLedger();
            if (dialog.Encrypted.IsChecked == true)
            {
                var registry = ledger.Snapshot();
                if (registry.GetValueOrDefault(pin)?.Policy is "banned" or "revoked")
                    throw new UnauthorizedAccessException(Ui.Get("CheckTheKeyStatus"));
                var room = Guid.NewGuid();
                using var identity = IdentityStore.Default().Open(true);
                if (Tunnel.Fingerprint(identity) != dialog.PublisherPin ||
                    (dialog.SavedPeer.SelectedIndex > 0 && registry.GetValueOrDefault(pin)?.Policy != "known"))
                    throw new System.Security.Authentication.AuthenticationException();
                encrypted = new Tunnel(identity, room, true);
                var note = new System.Windows.Controls.TextBox {
                    Text = $"wss://{host}:{dialog.ReadPort} {room:N} {Tunnel.Fingerprint(identity)}",
                    IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12)
                };
                var invite = new Window { Owner = this, Title = dialog.SavedPeer.SelectedIndex > 0 ? Ui.Get("ReconnectInvite") : Ui.Get("PairInvite"), Width = 670,
                    Height = 150, Content = note, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                bool waiting = true;
                invite.Closed += (_,_) => { if (waiting) cancel.Cancel(); };
                try
                {
                    await encrypted.Connect(new Uri($"wss://{host}:{dialog.WritePort}"), dialog.Secret.Password,
                        pin, () => { invite.Show(); note.Focus(); note.SelectAll(); }, cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                }
                finally
                {
                    waiting = false;
                    dialog.Secret.Clear();
                    if (invite.IsVisible) invite.Close();
                }
                // In-memory authorization and chat only. Never start a plaintext HTTP listener.
                local = new LiveReceiver();
                started = local.Start(id,minutes,registry,dialog.ChatName);
                local.AttachPeer(id,pin);
            }
            else if (dialog.LocalMode.IsChecked == true)
            {
                local = await LiveReceiver.OpenLocalAsync(cancel.Token);
                started = local.Start(id, minutes, ledger.Snapshot(), dialog.ChatName);
            }
            else
            {
                client.DefaultRequestHeaders.Authorization = new("Bearer", dialog.Secret.Password);
                dialog.Secret.Clear();
                client.DefaultRequestHeaders.Add("X-Session", id);
                var root = $"https://{host}:{dialog.WritePort}/v6";
                using var legacy = await client.GetAsync(root + "/legacy", cancel.Token);
                if (!legacy.IsSuccessStatusCode) throw new InvalidOperationException(Ui.Get("CannotRetrieveTheLegacyLedgerCheck"));
                var keys = await legacy.Content.ReadFromJsonAsync<Dictionary<string,LiveReceiver.Registration>>(cancel.Token);
                ledger.Import(root, keys ?? throw new InvalidOperationException(Ui.Get("EmptyLegacyLedgerResponse")));
                remoteStartSent = true;
                using var start = new HttpRequestMessage(HttpMethod.Post,$"{root}/start?minutes={minutes}") {
                    Content = JsonContent.Create(ledger.Snapshot())
                };
                start.Headers.Add("X-Kinako-Publisher",Convert.ToBase64String(Encoding.UTF8.GetBytes(dialog.ChatName)));
                using var sync = await client.SendAsync(start,cancel.Token);
                sync.EnsureSuccessStatusCode();
                started = true;
            }
            cancel.Token.ThrowIfCancellationRequested();
            if (!started) throw new InvalidOperationException();
            cancel.CancelAfter(TimeSpan.FromMinutes(minutes));
            Masks.Sharing = true;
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
                    MessageBox.Show(this, Ui.Get("CannotCreateLogsSharingWillStop") + ex.Message);
                    return;
                }
            }
            panels = new LivePanels(host, dialog.ReadPort, dialog.WritePort, id, local != null, StopLive, Masks.Managing || dialog.Review.IsChecked == true, ClearRecent,
                mode => { if (!cancel.IsCancellationRequested) ShowAccess(mode); }, Manage, encrypted != null);
            panels.LoadBlacklist = () => Task.FromResult<Dictionary<string,string>?>(ledger.Banned());
            LiveButton.Content = Ui.Get("StopSharing");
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
            if (encrypted != null) panels.ShowViewers();
            var chat = new ChatPane(panels.Colors, async message =>
            {
                if (cancel.IsCancellationRequested) return 423;
                try { Masks.VerifyStore(); } catch (System.IO.IOException) { AbortMask(); return 423; }
                var safe = MaskText(message);
                if (safe != message) Record(l => l.Audit("チャット送信前の自動マスク", 1));
                cancel.Token.ThrowIfCancellationRequested();
                if (encrypted != null && !local!.Stats().Viewers!.Any(v => v.State == "approved")) return 423;
                if (local != null) return local.PostChat(id, safe);
                using var body = new StringContent(safe, Encoding.UTF8);
                using var reply = await client.PostAsync($"https://{host}:{dialog.WritePort}/v4/chat", body, cancel.Token);
                return (int)reply.StatusCode;
            }, text => InsertIntoShell(this, text, false), dialog.ChatName);
            ChatSlot.Content = chat;
            ChatSlot.Visibility = Visibility.Visible;
            collecting = true;
            ClearRecent(initial: !panels.Full || dialog.ExcludePrevious.IsChecked == false);
            showNormalEnd = true;
            Status.Text = dialog.RememberHost() ? Ui.Get("SharingActive") : Ui.Get("SharingActiveHistoryNotSaved");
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
                        panels.TimeResult(Ui.Get("CannotUpdateUpgradeUbuntuReceiverTo"));
                        continue;
                    }
                    cancel.Token.ThrowIfCancellationRequested();
                    cancel.CancelAfter(TimeSpan.FromSeconds(updated.Seconds));
                    prompted = updated.Seconds <= 300;
                    if (replace) panels.TimeResult(Ui.Get("TimeRemainingSetToMinutes", duration));
                    Record(l => l.Write(replace ? "残り配信時間変更" : "配信延長", duration));
                }
                Masks.VerifyStore();
                var version = panels.Version;
                var snapshot = panels.Snapshot(recent, clipped, frameRevision);
                cancel.Token.ThrowIfCancellationRequested();
                var value = panels.Payload(snapshot);
                // Both modes retain their published value until explicitly replaced or locked.
                LiveReceiver.Activity activity;
                if (encrypted != null)
                    activity = await local!.Exchange(encrypted,id,pin,value,!panels.Full,cancel.Token);
                else if (local != null)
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
                Record(l => l.Observe(activity, activity.ReviewClosed ? null : value, maskRevision: Masks.Revision));
                cancel.Token.ThrowIfCancellationRequested();
                if (panels.Version != version) continue;
                approvedCount = activity.Viewers?.Count(v => v.State == "approved") ?? 0;
                panels.Accepted(snapshot, activity);
                chat.Refresh(activity.Chat, panels.ChatAudience);
                for (int tick = 0; tick < 10 && !requestedMinutes.HasValue && !extend && version == panels.Version; tick++)
                    await Task.Delay(100, cancel.Token);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (System.Security.Authentication.AuthenticationException) when (encrypted != null || dialog.Encrypted.IsChecked == true)
        {
            showNormalEnd = false;
            Status.Text = Ui.Get("IdentityChanged");
            MessageBox.Show(this,Status.Text,Ui.Get("SecurePreview"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        catch (Exception ex) when (LiveReceiver.PortBusy(ex))
        {
            showNormalEnd = false;
            Status.Text = Ui.Get("PortBusySharingNotStarted");
            MessageBox.Show(this, Ui.Get("PortIsBusyIfAnotherKinakoShell"), Ui.Get("LiveSharing"));
        }
        catch (Exception ex) { showNormalEnd = false; Status.Text = Ui.Get("SharingError") + ex.Message; }
        finally
        {
            Masks.FilterFailed -= AbortMask;
            if (maskFailed) Status.Text = Ui.Get("MaskFailed");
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
            LiveButton.Content = Ui.Get("Stopping");
            ShowAccess(AccessMode.Stopping);
            bool stopped = true;
            if (showNormalEnd && !logFailed) Status.Text = Ui.Get("Stopping");
            try
            {
                encrypted?.Dispose();
                if (started && !maskFailed && showNormalEnd && log?.HasEvents == true)
                {
                    try
                    {
                        var final = local?.Stats() ?? await Send(HttpMethod.Patch, null, CancellationToken.None);
                        Record(l => l.Observe(final, null, final: true));
                    }
                    catch (Exception) { Record(l => l.Write("終了直前の取得失敗")); }
                }
                if (local != null) { local.Stop(id); await local.DisposeAsync(); }
                else if (started || remoteStartSent) await Send(HttpMethod.Delete, null, CancellationToken.None);
            }
            catch when (local != null) { stopped = false; Status.Text = Ui.Get("CouldNotStopTheBuiltIn"); }
            catch { stopped = false; Status.Text = Ui.Get("StopUnconfirmedTheReceiverExpiresSeconds"); }
            if (stopped && showNormalEnd && !logFailed) Status.Text = Ui.Get("SharingEnded");
            Record(l =>
            {
                l.Write(started ? "共有終了" : "共有未開始");
                l.Dispose();
            });
            if (logFailed) Status.Text += Ui.Get("LogError");
            Masks.Sharing = false;
            ledger?.Dispose();
            live = null;
            liveFinished.TrySetResult();
            liveFinished = null;
            LiveButton.IsEnabled = true;
            ShowSharing(false);
            ShowAccess(stopped ? AccessMode.Off : AccessMode.StopUnknown);
        }
    }
}
