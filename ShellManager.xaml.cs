using Microsoft.Win32;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace KinakoShell;

internal static class ManualShells
{
    static readonly string FileName = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "KinakoShell", "shells.dpapi");

    public static List<ShellProfile> Load()
    {
        byte[] data;
        try { data = File.ReadAllBytes(FileName); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        var profiles = JsonSerializer.Deserialize<List<ShellProfile>>(
            ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser)) ?? throw new InvalidDataException();
        if (profiles.Any(p => p == null || !p.ValidManual()) ||
            profiles.Select(p => p.Id).Distinct().Count() != profiles.Count) throw new InvalidDataException();
        return profiles;
    }

    public static void Store(List<ShellProfile> profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var temp = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(profiles),
                null, DataProtectionScope.CurrentUser));
            File.Move(temp, FileName, true);
        }
        finally { File.Delete(temp); }
    }
}

public partial class ShellManager : Window
{
    List<ShellProfile> items;
    ShellProfile? Current => Profiles.SelectedItem as ShellProfile;
    internal string? SavedId { get; private set; }

    internal ShellManager(List<ShellProfile> profiles)
    {
        InitializeComponent();
        items = profiles;
        Profiles.ItemsSource = items;
        Populate();
    }

    void Populate()
    {
        var item = Current;
        LabelBox.Text = item?.Name ?? "";
        Executable.Text = item?.Source ?? item?.Exe ?? "";
        Folder.Text = item?.WorkingDirectory ?? "";
        Resolved.Text = item?.ResolveLaunch()?.Exe ?? "";
        Arguments.Text = item?.Arguments ?? "";
        Remove.IsEnabled = item != null;
        Save.Content = item == null ? "追加" : "更新";
        Notice.Text = item != null && Resolved.Text.Length == 0
            ? "実行ファイルまたは作業先を確認してください。"
            : item != null && !string.Equals(item.Exe, Resolved.Text, StringComparison.OrdinalIgnoreCase)
                ? "登録時のパスと異なります。以前のパス  " + item.Exe : "";
    }

    void SelectProfile(object sender, SelectionChangedEventArgs e) => Populate();

    void NewProfile(object sender, RoutedEventArgs e)
    {
        Profiles.SelectedIndex = -1;
        Populate();
        LabelBox.Focus();
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "実行ファイル (*.exe)|*.exe" };
        if (picker.ShowDialog(this) != true) return;
        Executable.Text = picker.FileName;
        if (string.IsNullOrWhiteSpace(LabelBox.Text)) LabelBox.Text = Path.GetFileNameWithoutExtension(picker.FileName);
    }

    void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    void PathChanged(object sender, TextChangedEventArgs e)
    {
        Resolved?.Clear();
        if (Notice != null) Notice.Text = "";
    }

    void CheckPath(object sender, RoutedEventArgs e) => Detect();

    bool Detect()
    {
        Resolved.Text = ShellProfile.Resolve(Executable.Text) ?? "";
        var folder = ShellProfile.DirectoryFor(Folder.Text);
        if (Resolved.Text.Length == 0)
        {
            Notice.Text = "実行ファイルが見つかりません。絶対パスまたは PATH 上の .exe 名を指定してください。";
            return false;
        }
        if (folder == null && !string.IsNullOrWhiteSpace(Folder.Text))
        {
            Notice.Text = "作業ディレクトリの絶対パスを確認してください。";
            return false;
        }
        Notice.Text = "検出成功 • 作業先  " + (folder ?? "アプリから継承");
        return true;
    }

    void SaveProfile(object sender, RoutedEventArgs e)
    {
        if (!Detect()) return;
        var profile = new ShellProfile(Current?.Id ?? "manual:" + Guid.NewGuid().ToString("N"),
            LabelBox.Text.Trim(), Resolved.Text, Arguments.Text.Trim(), Executable.Text.Trim(), Folder.Text.Trim());
        if (!profile.ValidManual() || !File.Exists(profile.Exe))
        {
            Notice.Text = "表示名と、存在する .exe の絶対パスを指定してください。改行や制御文字は使用できません。";
            return;
        }
        if (items.Any(p => p.Id != profile.Id && StringComparer.OrdinalIgnoreCase.Equals(p.Name, profile.Name)))
        {
            Notice.Text = "別の表示名を指定してください。";
            return;
        }
        if (MessageBox.Show(this, $"この実行先を登録しますか？\n{profile.Exe}\n既定に設定した場合は次回から自動起動します。",
            "起動先の確認", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var next = items.ToList();
        if (Current == null) next.Add(profile);
        else next[Profiles.SelectedIndex] = profile;
        Commit(next, profile);
    }

    void DeleteProfile(object sender, RoutedEventArgs e)
    {
        if (Current is not { } item || MessageBox.Show(this, $"「{item.Name}」の登録を削除しますか？実行ファイルは残ります。",
            "登録の削除", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Commit(items.Where(p => p.Id != item.Id).ToList(), null);
    }

    void Commit(List<ShellProfile> next, ShellProfile? selected)
    {
        try { ManualShells.Store(next); }
        catch (Exception) { Notice.Text = "保存できません。保存先の権限と空き容量を確認してください。"; return; }
        items = next;
        SavedId = selected?.Id;
        Profiles.ItemsSource = items;
        Profiles.SelectedItem = selected;
        Populate();
        Notice.Text = selected == null ? "登録を削除しました。" : "保存しました。閉じてからメイン画面で起動できます。";
    }
}
