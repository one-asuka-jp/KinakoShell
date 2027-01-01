using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace KinakoShell;

public partial class LiveWindow
{
    static readonly string DefaultRoot = Path.Combine(AppContext.BaseDirectory, "log");
    static readonly string RootSetting = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "KinakoShell", "log-root.dpapi");

    void LoadRoot()
    {
        LogRoot.Text = DefaultRoot;
        try
        {
            if (File.Exists(RootSetting))
                LogRoot.Text = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    File.ReadAllBytes(RootSetting), null, DataProtectionScope.CurrentUser));
        }
        catch { HistoryNote.Text = Ui.Get("CannotReadLogFolderSettingsShowing"); }
    }

    void ChooseRoot(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = Ui.Get("DefaultLogFolder") };
        if (Directory.Exists(LogRoot.Text)) picker.InitialDirectory = LogRoot.Text;
        if (picker.ShowDialog(this) == true) SetRoot(picker.FolderName);
    }

    void ResetRoot(object sender, RoutedEventArgs e) => SetRoot(DefaultRoot);

    void SetRoot(string path)
    {
        try
        {
            if (path == DefaultRoot) File.Delete(RootSetting);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RootSetting)!);
                File.WriteAllBytes(RootSetting, ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(path), null, DataProtectionScope.CurrentUser));
            }
        }
        catch { MessageBox.Show(this, Ui.Get("CannotSaveTheFolderPreferenceThis")); }
        LogRoot.Text = path;
    }
}
