using System.Windows.Media;
using Wpf.Ui.Controls;

namespace KinakoShell;

public partial class MainWindow
{
    void OpenViewers(object sender, System.Windows.RoutedEventArgs e) => panels?.ShowViewers();

    int approvedCount;
    void ShowAccess(string mode)
    {
        var display = AccessDisplay.For(mode, approvedCount);
        AccessLabel.Text = display.Label;
        AccessBadge.IsEnabled = panels != null;
        AccessBadge.ToolTip = display.Hint + (panels == null ? "" : "\nクリックで閲覧者管理を開きます。");
        AccessBadge.Background = (Brush)FindResource("Access" + display.Tone);
        AccessIcon.Symbol = display.Tone switch
        {
            "Live" => SymbolRegular.Live20,
            "Fixed" => SymbolRegular.Eye20,
            "Held" => SymbolRegular.LockClosed20,
            "Pending" => SymbolRegular.ArrowSync20,
            _ => SymbolRegular.EyeOff20
        };
    }

    void ShowSharing(bool sharing)
    {
        LiveButton.Content = sharing ? "共有停止" : "ライブ共有…";
        LiveButton.Appearance = sharing ? ControlAppearance.Danger : ControlAppearance.Primary;
        LiveButton.Icon = new SymbolIcon { Symbol = sharing ? SymbolRegular.ShareScreenStop20 : SymbolRegular.ShareScreenStart20 };
    }
}
