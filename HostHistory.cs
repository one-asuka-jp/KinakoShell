using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace KinakoShell;

public partial class LiveWindow
{
    private record Destination(string Host, bool Local);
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
        var current = new Destination(HostBox.Text.Trim().ToLowerInvariant(), LocalMode.IsChecked == true);
        try
        {
            WriteHistory(history.Where(x => x.Local != current.Local)
                .Concat(history.Where(x => x.Local == current.Local && x != current).Prepend(current).Take(10)).ToList());
            return true;
        }
        catch { return false; }
    }

    void ForgetHost(object sender, RoutedEventArgs e)
    {
        if (!historyReady) return;
        var current = new Destination(HostBox.Text.Trim().ToLowerInvariant(), LocalMode.IsChecked == true);
        if (!history.Contains(current)) { HistoryNote.Text = "削除する履歴を選択してください。"; return; }
        try
        {
            WriteHistory(history.Where(x => x != current).ToList());
            RefreshHistory();
            HistoryNote.Text = "履歴から削除しました。";
        }
        catch { HistoryNote.Text = "履歴を変更できません。"; }
    }
}
