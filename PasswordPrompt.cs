using System.Windows;
using System.Windows.Controls;

namespace KinakoShell;

internal static class PasswordPrompt
{
    public static string Ask(Window owner, bool create)
    {
        var dialog = new Window { Background = owner.Background, Foreground = owner.Foreground, Owner = owner, Title = Ui.Get("MasterPasswordForMasks"), Width = 450,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = create
            ? Ui.Get("UseAtLeastCharactersLostPasswords")
            : Ui.Get("UnlockSavedMasksCancelingPreventsLive") });
        var password = new PasswordBox { Padding = new Thickness(6), Margin = new Thickness(0,10,0,10) };
        var confirm = new PasswordBox { Padding = new Thickness(6) };
        panel.Children.Add(password);
        if (create)
        {
            panel.Children.Add(new TextBlock { Text = Ui.Get("ConfirmPassword") });
            panel.Children.Add(confirm);
        }
        var ok = new Button { Content = create ? Ui.Get("SetAndSave") : Ui.Get("Unlock"), IsDefault = true };
        ok.Click += (_,_) =>
        {
            if (create && (password.Password.Trim().Length < 12 || password.Password != confirm.Password))
            { MessageBox.Show(dialog, Ui.Get("EnterMatchingPasswordsWithAtLeast")); return; }
            dialog.DialogResult = true;
        };
        panel.Children.Add(ok);
        panel.Children.Add(new Button { Content = Ui.Get("Cancel"), IsCancel = true });
        dialog.Content = panel;
        dialog.Loaded += (_,_) => password.Focus();
        try
        {
            if (dialog.ShowDialog() != true) throw new OperationCanceledException();
            return password.Password;
        }
        finally
        {
            password.Clear();
            confirm.Clear();
        }
    }
}
