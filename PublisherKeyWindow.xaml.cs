using System.Windows;

namespace KinakoShell;

public partial class PublisherKeyWindow : Window
{
    public string CurrentPin => Fingerprint.Text;

    public PublisherKeyWindow(string pin)
    {
        InitializeComponent();
        Fingerprint.Text = pin;
    }

    void RotateKey(object sender,RoutedEventArgs e)
    {
        if (MessageBox.Show(this,Ui.Get("RotateWarning"),Ui.Get("RotatePublisher"),MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            using var ledger = new PublisherLedger();
            using var key = IdentityStore.Default().Open(true,true);
            Fingerprint.Text = Tunnel.Fingerprint(key);
        }
        catch (Exception ex) { MessageBox.Show(this,Ui.Get("IdentityError")+ex.Message); }
    }
}
