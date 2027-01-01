using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace KinakoShell;

public partial class LiveWindow
{
    private record Destination(string Host, bool Local, int? ReadPort = null, int? WritePort = null);
    internal int ReadPort { get; private set; }
    internal int WritePort { get; private set; }

    void ResetPorts(object sender, RoutedEventArgs e) => SetPorts(null);

    void SetPorts(Destination? entry)
    {
        ReadBox.Text = (entry?.ReadPort ?? 18743).ToString();
        WriteBox.Text = (entry?.WritePort ?? 18744).ToString();
        if (historyReady)
            HistoryNote.Text = entry is { ReadPort: null }
                ? "旧履歴です。新しい標準ポートを表示しています。Serve の設定と照合してください。"
                : "入力欄の ▼ から履歴を選択できます。";
    }

    Destination? FindHost(string host) => history.FirstOrDefault(x =>
        x.Local == (LocalMode.IsChecked == true) && string.Equals(x.Host, host.Trim(), StringComparison.OrdinalIgnoreCase));
    static readonly string HistoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KinakoShell", "receivers.dpapi");
    List<Destination> history = new();
    bool historyReady;

    void LoadHistory()
    {
        try
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(HistoryPath), null, DataProtectionScope.CurrentUser);
            history = JsonSerializer.Deserialize<List<Destination>>(data) ?? throw new InvalidDataException();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch { HistoryNote.Text = "履歴が読めないため保存を停止しました。手入力できます。"; return; }
        historyReady = true;
        RefreshHistory();
    }

    void RefreshHistory()
    {
        Secret.Clear();
        HostBox.Text = "";
        SetPorts(null);
        HostBox.ItemsSource = history.Where(x => x.Local == LocalMode.IsChecked).Select(x => x.Host).ToArray();
    }

    void WriteHistory(List<Destination> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
        var tmp = HistoryPath + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tmp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(list), null, DataProtectionScope.CurrentUser));
        File.Move(tmp, HistoryPath, true);
        history = list;
    }

    internal bool RememberHost()
    {
        if (!historyReady || Remember.IsChecked != true) return true;
        var current = new Destination(HostBox.Text.Trim().ToLowerInvariant(), LocalMode.IsChecked == true, ReadPort, WritePort);
        try
        {
            WriteHistory(history.Where(x => x.Local != current.Local)
                .Concat(history.Where(x => x.Local == current.Local && x.Host != current.Host).Prepend(current).Take(10)).ToList());
            return true;
        }
        catch { return false; }
    }

    void ForgetHost(object sender, RoutedEventArgs e)
    {
        if (!historyReady) return;
        var current = FindHost(HostBox.Text);
        if (current == null) { HistoryNote.Text = "削除する履歴を選択してください。"; return; }
        try
        {
            WriteHistory(history.Where(x => x != current).ToList());
            RefreshHistory();
            HistoryNote.Text = "履歴から削除しました。";
        }
        catch { HistoryNote.Text = "履歴を変更できません。"; }
    }
}
