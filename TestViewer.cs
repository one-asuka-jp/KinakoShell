using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace KinakoShell;

internal sealed partial class LivePanels
{
    readonly System.Collections.Generic.List<Window> testWindows = new();
    int testNumber;
    readonly HashSet<string> testFingerprints = new();

    private async void ShowTestViewer(string endpoint)
    {
        if (finished) return;
        var label = $"TestViewer-{++testNumber}";
        var window = Panel($"KinakoShell  |  仮想閲覧者 {testNumber}", 940, 520);
        testWindows.Add(window);
        window.MinWidth = 620;
        var body = new DockPanel { Margin = new Thickness(14) };
        var header = new StackPanel();
        var status = Label("接続中…");
        header.Children.Add(Label("テスト用 • 同時起動数に応じて取得間隔を調整します。公開中は取得回数に含まれます。"));
        header.Children.Add(Label(endpoint));
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = signer.ExportParameters(false).Q;
        var pub = point.X!.Concat(point.Y!).ToArray();
        testFingerprints.Add(Convert.ToHexString(SHA256.HashData(pub)));
        header.Children.Add(Label("仮想閲覧者の鍵指紋  " + Convert.ToHexString(SHA256.HashData(pub))));
        header.Children.Add(status);
        header.Children.Add(Pin(window));
        DockPanel.SetDock(header, Dock.Top);
        var content = Field();
        body.Children.Add(header);
        body.Children.Add(content);
        window.Content = body;
        using var cancel = new CancellationTokenSource();
        window.Closed += (_,_) =>
        {
            testWindows.Remove(window);
            content.Clear();
            cancel.Cancel();
        };

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 512 * 1024
        };

        client.DefaultRequestHeaders.Add("X-Kinako-Viewer", label);
        async Task<HttpResponseMessage> Signed(string path, string? message = null)
        {
            using var challenge = JsonDocument.Parse(await client.GetStringAsync(new Uri(new Uri(endpoint), "/challenge"), cancel.Token));
            var nonce = challenge.RootElement.GetProperty("nonce").GetString()!;
            if (challenge.RootElement.GetProperty("session").GetString() != sessionId) throw new InvalidOperationException();
            using var request = new HttpRequestMessage(message == null ? HttpMethod.Get : HttpMethod.Post, new Uri(new Uri(endpoint), path));
            request.Headers.Add("X-Kinako-Nonce", nonce);
            request.Headers.Add("X-Kinako-Key", Convert.ToBase64String(pub));
            var data = System.Text.Encoding.UTF8.GetBytes($"KinakoShell/2\n{sessionId}\n{nonce}\n{request.Method}\n{path}\n{label}" + (message == null ? "" : "\n" + message));
            request.Headers.Add("X-Kinako-Signature", Convert.ToBase64String(signer.SignData(data, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
            if (message != null) request.Content = new StringContent(message, System.Text.Encoding.UTF8);
            return await client.SendAsync(request, cancel.Token);
        }
        var chat = new ChatPane(async message =>
        {
            using var reply = await Signed("/chat", message);
            return (int)reply.StatusCode;
        });
        DockPanel.SetDock(chat, Dock.Right);
        body.Children.Insert(1, chat);
        window.Show();
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                var version = Version;
                try
                {
                    using var response = await Signed("/tail");
                    LiveReceiver.ChatLine[]? lines = null;
                    var text = "";
                    var state = (int)response.StatusCode switch
                    {
                        202 => "閲覧者管理で指紋を照合して登録・承認してください",
                        403 => "拒否・禁止・失効",
                        429 => "受付上限 • 自動再試行中",
                        423 => "閲覧禁止",
                        401 => "認証不可・共有終了",
                        200 => "取得成功",
                        _ => "取得できません"
                    };
                    if ((int)response.StatusCode is 200 or 423)
                    {
                        using var messages = await Signed("/chat");
                        if ((int)messages.StatusCode == 200)
                            lines = await messages.Content.ReadFromJsonAsync<LiveReceiver.ChatLine[]>(cancel.Token);
                    }
                    if ((int)response.StatusCode == 200)
                    {
                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel.Token));
                        text = VisibleText(doc.RootElement.GetProperty("text").GetString() ?? "");
                    }
                    if (cancel.IsCancellationRequested) return;
                    if (version != Version || pending) { text = ""; state = "切り替え中"; }
                    chat.Refresh(lines);
                    var code = response.Headers.TryGetValues("X-Kinako-Viewer-Code", out var codes) ? codes.FirstOrDefault() : "";
                    status.Text = $"{code}  {state}   HTTP {(int)response.StatusCode}   {DateTime.Now:HH:mm:ss}";
                    if (content.Text != text) { content.Text = text; content.ScrollToEnd(); }
                }
                catch (Exception) when (!cancel.IsCancellationRequested)
                {
                    chat.Refresh(null);
                    content.Clear();
                    status.Text = "取得失敗 • 接続先を確認してください。再試行中…";
                }
                await Task.Delay(Math.Max(1000, testWindows.Count * 400), cancel.Token);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (HttpRequestException) when (cancel.IsCancellationRequested) { }
    }
}
