using System.Windows;
using System.Windows.Controls;

namespace KinakoShell;

internal static class PasswordPrompt
{
    public static string Ask(Window owner, bool create)
    {
        var dialog = new Window { Background = owner.Background, Foreground = owner.Foreground, Owner = owner, Title = "マスク保存用マスターパスワード", Width = 450,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = create
            ? "12文字以上で設定してください。忘れた場合は復元できません。"
            : "固定機密のマスク設定を解除します。キャンセルするとライブ共有は開始できません。" });
        var password = new PasswordBox { Padding = new Thickness(6), Margin = new Thickness(0,10,0,10) };
        var confirm = new PasswordBox { Padding = new Thickness(6) };
        panel.Children.Add(password);
        if (create)
        {
            panel.Children.Add(new TextBlock { Text = "確認のため再入力" });
            panel.Children.Add(confirm);
        }
        var ok = new Button { Content = create ? "設定して保存" : "解除", IsDefault = true };
        ok.Click += (_,_) =>
        {
            if (create && (password.Password.Trim().Length < 12 || password.Password != confirm.Password))
            { MessageBox.Show(dialog, "12文字以上の同じパスワードを入力してください。"); return; }
            dialog.DialogResult = true;
        };
        panel.Children.Add(ok);
        panel.Children.Add(new Button { Content = "キャンセル", IsCancel = true });
        dialog.Content = panel;
        dialog.Loaded += (_,_) => password.Focus();
        if (dialog.ShowDialog() != true) throw new OperationCanceledException();
        var result = password.Password;
        password.Clear();
        confirm.Clear();
        return result;
    }
}
