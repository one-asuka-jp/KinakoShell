using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace KinakoShell;

public sealed class TextExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Ui.Get(key);
}

public partial class App : Application
{
    static readonly string LanguagePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KinakoShell", "language.txt");
    internal static string Preference { get; private set; } = "auto";

    public App()
    {
        try
        {
            if (File.Exists(LanguagePath)) Preference = File.ReadAllText(LanguagePath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (Preference is not ("ja" or "en")) Preference = "auto";
        var language = Ui.Resolve(Preference, CultureInfo.CurrentUICulture);
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = language;
    }

    internal static void SaveLanguage(string choice)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LanguagePath)!);
        File.WriteAllText(LanguagePath, choice);
        Preference = choice;
    }
}

public partial class MainWindow
{
    void ChooseLanguage(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (FrameworkElement)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (code, label) in new[] { ("auto",Ui.Get("Automatic")), ("ja","日本語"), ("en","English") })
        {
            var item = new MenuItem { Header = label, IsChecked = App.Preference == code };
            item.Click += (_, _) =>
            {
                if (App.Preference == code) return;
                try
                {
                    App.SaveLanguage(code);
                    MessageBox.Show(this, Ui.Get("RestartLanguage"), Ui.Get("Language"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(this, Ui.Get("LanguageError"), Ui.Get("Language"));
                }
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
