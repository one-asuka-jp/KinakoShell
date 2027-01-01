using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace KinakoShell;

public partial class MainWindow
{
    private async void Share(object sender, RoutedEventArgs args)
    {
        if (!ready) return;
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        var source = session;
        try
        {
            var json = await View.CoreWebView2.ExecuteScriptAsync("shareSnapshot()");
            if (!IsVisible || source != session) return;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var result = doc.RootElement;
            var text = result.GetProperty("text").GetString();
            if (string.IsNullOrWhiteSpace(text))
            {
                Status.Text = Ui.Get("NoTextToShare");
                return;
            }
            var preview = new ShareWindow(result.GetProperty("selected").GetBoolean(), text) { Owner = this };
            preview.Closed += (_,_) =>
            {
                if (preview.Result.Length > 0) Status.Text = preview.Result;
                button.IsEnabled = true;
            };
            preview.Show();
        }
        catch (Exception ex) { Status.Text = Ui.Get("CannotPrepareSharing") + ex.Message; }
        finally { if (!OwnedWindows.OfType<ShareWindow>().Any()) button.IsEnabled = true; }
    }
}

public partial class ShareWindow : Window
{
    public string Result { get; private set; } = "";

    public ShareWindow(bool selected, string text)
    {
        InitializeComponent();
        SourceLabel.Text = selected ? Ui.Get("EditSelection") : Ui.Get("EditVisibleScreen");
        Editor.Text = text;
        Editor.SelectionChanged += (_,_) => { if (Masks.Managing && !masking) Masks.Preview(Editor.SelectedText); };
    }

    private void ManageMasks(object sender, RoutedEventArgs args) { Masks.Open(this); Masks.Preview(Editor.SelectedText); }
    private bool masking;
    private void Mask(object sender, RoutedEventArgs args)
    {
        masking = true;
        try { MaskSelection(this, Editor); }
        finally { masking = false; Masks.Preview(""); }
    }

    internal static void MaskSelection(Window owner, System.Windows.Controls.TextBox editor)
    {
        var selected = editor.SelectedText;
        if (selected.Length == 0)
        {
            MessageBox.Show(owner, Ui.Get("SelectTextToHide"));
            return;
        }
        if (Masks.Ready(owner)) Masks.Remember(selected);
        int start = editor.SelectionStart;
        var masked = editor.Text.Replace(selected, Masks.Labels.Marker("MANUAL", selected), StringComparison.Ordinal);
        using (editor.DeclareChangeBlock())
        {
            editor.SelectAll();
            editor.SelectedText = masked;
        }
        editor.CaretIndex = Math.Min(start, editor.Text.Length);
        editor.Focus();
    }

    private void Cancel(object sender, RoutedEventArgs args) => Close();
    private void CopyText(object sender, RoutedEventArgs args) => Export(false);
    private void Save(object sender, RoutedEventArgs args) => Export(true);

    private void Export(bool save)
    {
        if (string.IsNullOrWhiteSpace(Editor.Text))
        {
            Notice.Text = Ui.Get("NothingToShare");
            return;
        }
        if (!Masks.CheckExport(this, Editor)) return;
        var content = Ui.Get("TheFollowingTextIsTerminalOutput") + Editor.Text;
        try
        {
            if (save)
            {
                var dialog = new SaveFileDialog { Filter = Ui.Get("TextTxtTxt"), FileName = "KinakoShell.txt" };
                if (dialog.ShowDialog(this) != true) return;
                if (!Masks.CheckExport(this, Editor)) return;
                File.WriteAllText(dialog.FileName, content);
                Result = Ui.Get("SavedAttachTheFileToThe");
            }
            else
            {
                Clipboard.SetText(content);
                Result = Ui.Get("CopiedPasteIntoTheAIChat");
            }
            Close();
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
}
