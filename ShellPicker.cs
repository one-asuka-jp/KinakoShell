using System.IO;
using System.Windows;

namespace KinakoShell;

public partial class MainWindow
{
    static readonly string Preference = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "KinakoShell", "shell.txt");
    string activeShell = "";
    bool switching;
    string? preferredPowerShell;

    void ManageShells(object sender, RoutedEventArgs e)
    {
        if (switching) return;
        var previous = (ShellChoice.SelectedItem as ShellProfile)?.Id;
        ShellManager dialog;
        try { dialog = new ShellManager(ManualShells.Load()) { Owner = this }; }
        catch (Exception)
        {
            MessageBox.Show(this, "手動登録を読み込めません。登録ファイルは変更しません。");
            return;
        }
        dialog.ShowDialog();
        InitializeShells(dialog.SavedId ?? previous);
        Local.IsEnabled = ready && ShellChoice.SelectedItem != null;
    }

    void InitializeShells(string? selection = null)
    {
        var choices = ShellProfile.Installed();
        try { choices.AddRange(ManualShells.Load().Where(p => p.ResolveLaunch() != null)); }
        catch (Exception) { MessageBox.Show(this, "手動登録を読み込めないため、自動検出したシェルのみ表示します。"); }
        string id = "cmd";
        try
        {
            var lines = File.Exists(Preference) ? File.ReadAllLines(Preference) : [];
            id = lines.FirstOrDefault() ?? "cmd";
            preferredPowerShell = id == "pwsh" ? lines.ElementAtOrDefault(1) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ShellChoice.ItemsSource = choices;
        ShellChoice.SelectedItem = ShellProfile.Preferred(choices, selection ?? id);
        SaveShell.IsEnabled = choices.Count > 0;
    }

    void SaveDefault(object sender, RoutedEventArgs e)
    {
        if (ShellChoice.SelectedItem is not ShellProfile profile) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Preference)!);
            if (profile.Id == "pwsh")
            {
                if (MessageBox.Show(this, $"次回からこのファイルを自動起動しますか？\n{profile.Exe}",
                    "既定シェル", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                File.WriteAllLines(Preference, [profile.Id, profile.Exe]);
                preferredPowerShell = profile.Exe;
            }
            else File.WriteAllText(Preference, profile.Id);
            MessageBox.Show(this, $"次回は {profile.Name} で起動します。", "既定シェル");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "既定シェルを保存できませんでした。");
        }
    }

    ShellProfile? PrepareShell()
    {
        if (ShellChoice.SelectedItem is not ShellProfile selected || selected.ResolveLaunch() is not { } target)
        {
            MessageBox.Show(this, "起動先または作業先が見つかりません。シェル管理で確認してください。");
            return null;
        }
        string? expected = selected.Id == "pwsh" ? preferredPowerShell : selected.Exe;
        bool confirm = expected != null
            ? !string.Equals(expected, target.Exe, StringComparison.OrdinalIgnoreCase)
            : selected.Source != null || selected.Name.Contains("(Store)");
        if (confirm && MessageBox.Show(this,
            $"起動先を確認してください。\n前回  {expected ?? "未確認"}\n今回  {target.Exe}\n今回のみ起動しますか？",
            "シェル起動", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return null;
        return target;
    }

    async Task SwitchTo()
    {
        if (switching || !ready || ShellChoice.SelectedItem == null) return;
        var target = PrepareShell();
        if (target == null) return;
        if (session != null && !Confirm()) return;
        switching = true;
        try
        {
            End("");
            Local.IsEnabled = ShellChoice.IsEnabled = false;
            if (liveFinished is { } pending) await pending.Task;
            if (IsLoaded && !closingAfterStop) Launch(target);
        }
        finally
        {
            ShellChoice.IsEnabled = true;
            switching = false;
        }
    }
}
