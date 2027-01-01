using System.Windows.Media;
using Wpf.Ui.Controls;

namespace KinakoShell;

public partial class MainWindow
{
    void OpenViewers(object sender, System.Windows.RoutedEventArgs e)
    {
        if (panels != null) { panels.ShowViewers(); return; }
        if (live != null) return;
        try
        {
            using var ledger = new PublisherLedger();
            LivePanels.ShowBlacklist(this, ledger.Banned(), decision =>
            {
                ledger.Record(decision);
                return Task.FromResult(true);
            }, () => false);
        }
        catch (Exception ex) { System.Windows.MessageBox.Show(this, ex.Message, Ui.Get("CannotOpenThePublisherLedger")); }
    }

    int approvedCount;
    void ShowAccess(AccessMode mode)
    {
        var display = AccessDisplay.For(mode, approvedCount);
        AccessLabel.Text = display.Label;
        AccessBadge.IsEnabled = panels != null || live == null;
        AccessBadge.ToolTip = display.Hint + (panels == null ? Ui.Get("ClickToManageDeniedViewers") : Ui.Get("ClickToManageViewers"));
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
        LiveButton.Content = sharing ? Ui.Get("StopSharing") : Ui.Get("ShareLive");
        LiveButton.Appearance = sharing ? ControlAppearance.Danger : ControlAppearance.Primary;
        LiveButton.Icon = new SymbolIcon { Symbol = sharing ? SymbolRegular.ShareScreenStop20 : SymbolRegular.ShareScreenStart20 };
    }
}
