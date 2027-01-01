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
            MessageBox.Show(this, Ui.Get("CannotReadCustomShellsTheFile"));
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
        catch (Exception) { MessageBox.Show(this, Ui.Get("CannotReadCustomShellsOnlyDetected")); }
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
                if (MessageBox.Show(this, Ui.Get("LaunchThisFileAutomaticallyNextTime", profile.Exe),
                    Ui.Get("DefaultShell"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                File.WriteAllLines(Preference, [profile.Id, profile.Exe]);
                preferredPowerShell = profile.Exe;
            }
            else File.WriteAllText(Preference, profile.Id);
            MessageBox.Show(this, Ui.Get("NextLaunchWillUse", profile.Name), Ui.Get("DefaultShell"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, Ui.Get("CannotSaveTheDefaultShell"));
        }
    }

    ShellProfile? PrepareShell()
    {
        if (ShellChoice.SelectedItem is not ShellProfile selected || selected.ResolveLaunch() is not { } target)
        {
            MessageBox.Show(this, Ui.Get("ExecutableOrWorkingDirectoryMissingCheck"));
            return null;
        }
        string? expected = selected.Id == "pwsh" ? preferredPowerShell : selected.Exe;
        bool confirm = expected != null
            ? !string.Equals(expected, target.Exe, StringComparison.OrdinalIgnoreCase)
            : selected.Source != null || selected.Name.Contains("(Store)");
        var knownName = expected ?? Ui.Get("Unverified");
        if (confirm && MessageBox.Show(this,
            Ui.Get("VerifyTheExecutablePreviousCurrentLaunch", knownName, target.Exe),
            Ui.Get("LaunchShell"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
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
