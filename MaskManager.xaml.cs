using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace KinakoShell;

internal enum MaskKind { Temporary, Secret, Identifier, Prefix }
internal record MaskStore(MaskItem[] Standard, SealedMasks? Vault);
internal record MaskItem(string Value, string Note, bool Persist, MaskKind Kind = MaskKind.Temporary)
{
    public string Hint => Kind switch
    {
        MaskKind.Prefix => "行末 • " + Value,
        MaskKind.Identifier => "識別 ••••",
        MaskKind.Secret => "機密 ••••",
        _ => "一時 ••••"
    };
    public string Duration => Persist ? (Kind == MaskKind.Secret ? "マスター＋DPAPI" : "DPAPI") : "アプリ終了まで";
    public override string ToString() => Hint;
}

internal static class Masks
{
    static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KinakoShell", "masks.dpapi");
    static List<MaskItem>? items;
    static MaskManager? manager;
    static readonly MaskFile storeFile = new(FileName);
    public static void VerifyStore() => storeFile.Verify();

    public static bool CheckExport(Window owner, System.Windows.Controls.TextBox editor, Action<string,int>? audit = null, bool review = false)
    {
        if (!Ready(owner)) return false;
        string text = editor.Text;
        if (text.Length > LiveMask.Limit)
        {
            MessageBox.Show(owner, "検査できる範囲は24,000文字までです。分割してください。");
            return false;
        }
        int spans = 0;
        var safe = Filter(text, report: n => spans = n);
        if (safe == text || (review && safe.Replace("\r\n", "\n") == text.Replace("\r\n", "\n"))) return true;
        audit?.Invoke("公開前の機密候補検出", spans);
        if (MessageBox.Show(owner, "機密情報の候補を検出したため公開を止めました。自動マスクを適用して再確認しますか？",
            "公開前検査", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            editor.SelectAll();
            editor.SelectedText = safe;
            audit?.Invoke("公開前の自動マスク適用", spans);
        }
        return false;
    }

    public static string Filter(string text, bool clipped = false, Action<int>? report = null) => LiveMask.Filter(text,
        Items.Where(x => x.Kind != MaskKind.Prefix).Select(x => x.Value),
        Items.Where(x => x.Kind == MaskKind.Prefix).Select(x => x.Value), clipped, report);

    static bool sharing;
    public static bool Sharing
    {
        get => sharing;
        set { sharing = value; manager?.UpdateLocks(); }
    }
    public static bool Managing => manager != null;
    public static event Action? ManagementChanged;
    public static void Preview(string text) => manager?.Preview(text);
    public static IReadOnlyList<MaskItem> Items => items ?? throw new InvalidOperationException();
    static byte[]? masterKey, salt;
    public static bool Legacy { get; private set; }

    static List<MaskItem> Load(Window owner)
    {
        var stored = storeFile.Load();
        if (stored == null) return new();
        var bytes = ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser);
        try
        {
            List<MaskItem> list;
            if (bytes.Length > 0 && bytes[0] == (byte)'[')
            {
                var old = JsonSerializer.Deserialize<MaskItem[]>(bytes) ?? throw new InvalidDataException();
                list = old.Select(i => i with { Kind = MaskKind.Identifier }).ToList();
                Legacy = list.Count > 0;
                if (Legacy) MessageBox.Show(owner, "旧版の保存項目は従来どおり DPAPI で保護されています。マスク管理で秘密の値は一時機密または固定機密に変更してください。");
            }
            else
            {
                var store = JsonSerializer.Deserialize<MaskStore>(bytes) ?? throw new InvalidDataException();
                list = store.Standard.ToList();
                if (store.Vault is { } blob)
                {
                    var key = MaskVault.Derive(PasswordPrompt.Ask(owner,false), blob.Salt);
                    try
                    {
                        var plain = MaskVault.Open(key, blob);
                        try { list.AddRange(JsonSerializer.Deserialize<MaskItem[]>(plain) ?? throw new InvalidDataException()); }
                        finally { CryptographicOperations.ZeroMemory(plain); }
                        masterKey = key;
                        salt = blob.Salt;
                    }
                    catch { CryptographicOperations.ZeroMemory(key); throw; }
                }
            }
            if (list.Any(x => string.IsNullOrEmpty(x.Value) || !x.Persist || !Enum.IsDefined(x.Kind)))
                throw new InvalidDataException();
            return list;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static bool Ready(Window owner)
    {
        try { items ??= Load(owner); VerifyStore(); return true; }
        catch (MaskConflict ex) { MessageBox.Show(owner, ex.Message); return false; }
        catch (OperationCanceledException) { return false; }
        catch (Exception)
        {
            MessageBox.Show(owner, "マスク一覧を開けません。マスターパスワードと Windows ユーザーを確認してください。共有は開始しません。");
            return false;
        }
    }

    public static void Remember(string value)
    {
        var item = Items.FirstOrDefault(i => i.Value == value && i.Kind != MaskKind.Prefix);
        if (item == null)
        {
            item = new(value, "手動マスク", false);
            items!.Add(item);
        }
        manager?.Reflect(item);
    }

    public static void Replace(Window owner, MaskItem? old, MaskItem? entry)
    {
        var list = Items.ToList();
        if (old != null) list.Remove(old);
        if (entry != null) list.Add(entry);
        if (old?.Persist == true || entry?.Persist == true)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            SealedMasks? vault = null;
            var fixedValues = list.Where(x => x.Persist && x.Kind == MaskKind.Secret).ToArray();
            if (fixedValues.Length > 0)
            {
                if (masterKey == null)
                {
                    salt = RandomNumberGenerator.GetBytes(16);
                    masterKey = MaskVault.Derive(PasswordPrompt.Ask(owner,true), salt);
                }
                var secret = JsonSerializer.SerializeToUtf8Bytes(fixedValues);
                try { vault = MaskVault.Seal(masterKey, salt!, secret); }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
            var standard = list.Where(x => x.Persist && x.Kind is MaskKind.Identifier or MaskKind.Prefix).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new MaskStore(standard, vault));
            try
            {
                storeFile.Save(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                if (vault == null && masterKey != null)
                {
                    CryptographicOperations.ZeroMemory(masterKey);
                    masterKey = salt = null;
                }
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        items = list;
    }

    public static void Open(Window owner)
    {
        if (manager != null)
        {
            manager.WindowState = WindowState.Normal;
            manager.Activate();
            return;
        }
        if (!Ready(owner)) return;
        var window = new MaskManager { Owner = Application.Current.MainWindow };
        manager = window;
        window.Closed += (_,_) =>
        {
            manager = null;
            ManagementChanged?.Invoke();
        };
        ManagementChanged?.Invoke();
        window.Show();
    }
}

public partial class MaskManager : Window
{
    MaskItem? Current => ItemsList.SelectedItem as MaskItem;
    public MaskManager()
    {
        InitializeComponent();
        Presets.ItemsSource = LiveMask.Defaults;
        Lists.SelectionChanged += (_,_) =>
        {
            if (Lists.SelectedIndex == 0 && Current != null) ItemsList.SelectedIndex = -1;
        };
        ItemsList.ItemsSource = Masks.Items;
        LoadItem();
    }

    string selection = "";
    string? mirrored;
    internal void Preview(string value)
    {
        if (value == selection) return;
        selection = value;
        bool available = Current == null && Reveal.IsChecked != true &&
            Note.Text.Length == 0 && Category.SelectedIndex == (int)MaskKind.Temporary &&
            (Hidden.Password.Length == 0 || Hidden.Password == mirrored);
        if (available)
        {
            Hidden.Password = value.Length <= 24000 ? value : "";
            mirrored = Hidden.Password;
        }
        else mirrored = null;
        UseSelection.IsEnabled = value.Length is > 0 and <= 24000;
        SelectionNote.Text = value.Length switch {
            0 => "モニターまたは共有クリップボードで対象を選択してください。",
            > 24000 => "選択範囲を24,000文字以内にしてください。",
            _ when available => $"選択中   ••••••  ({value.Length:N0} 文字)    対象文字列に反映しました",
            _ => $"選択中   ••••••  ({value.Length:N0} 文字)    「入力欄へ」で切り替え"
        };
    }

    void CopySelection(object sender, RoutedEventArgs e)
    {
        if (selection.Length is 0 or > 24000) return;
        var found = Masks.Items.FirstOrDefault(x => x.Value == selection && x.Kind != MaskKind.Prefix);
        if (found != null) { Reflect(found); return; }
        if (Current == null && (Note.Text.Length > 0 || Hidden.Password.Length > 0 && Hidden.Password != mirrored) &&
            MessageBox.Show(this, "編集中の入力を選択内容に入れ替えますか？", "マスク管理",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        NewItem(sender, e);
        Hidden.Password = selection;
        Note.Focus();
        Message.Text = "選択内容を取り込みました。メモを入力し「登録」を押してください。";
    }

    internal void Reflect(MaskItem item)
    {
        Lists.SelectedIndex = 1;
        ItemsList.Items.Refresh();
        // Preserve unrelated edits while the live monitor updates the list.
        if (Current == null && Note.Text.Length == 0 && (Hidden.Password.Length == 0 || Hidden.Password == mirrored) && VisibleValue.Text.Length == 0)
            ItemsList.SelectedItem = item;
        ItemsList.ScrollIntoView(item);
        Message.Text = "手動マスクを一覧に反映しました。";
    }

    private void CloseManager(object sender, RoutedEventArgs args) => Close();

    void LoadItem()
    {
        mirrored = null;
        var item = Current;
        Reveal.IsChecked = false;
        Hidden.Password = item?.Value ?? "";
        Note.Text = item?.Note ?? "";

        Category.SelectedIndex = (int)(item?.Kind ?? MaskKind.Temporary);
        Persist.IsChecked = item?.Persist == true;
        UpdateLocks();
    }

    internal void UpdateLocks()
    {
        var item = Current;
        Category.IsEnabled = item == null || !Masks.Sharing;
        Apply.Content = item == null ? "登録" : "更新";
        InsertRegistered.IsEnabled = item != null && item.Kind != MaskKind.Prefix;
        Remove.IsEnabled = item != null && !Masks.Sharing;
        bool locked = item != null && Masks.Sharing;
        Hidden.IsEnabled = !locked;
        VisibleValue.IsReadOnly = locked;
        Message.Text = Masks.Sharing ? "共有中は追加とメモ・保存期間の変更ができます。削除や文字列の変更は共有停止後に行ってください。" : "手動でマスクした値は、初期設定でアプリ終了まで保持します。";
    }
    void InsertValue(object sender, RoutedEventArgs e)
    {
        if (Current is { Kind: not MaskKind.Prefix } item && Owner is MainWindow shell)
            shell.InsertIntoShell(this, item.Value, true);
    }

    void SelectItem(object sender, RoutedEventArgs e) => LoadItem();
    void NewItem(object sender, RoutedEventArgs e) { Lists.SelectedIndex = 1; ItemsList.SelectedIndex = -1; LoadItem(); }
    void ShowValue(object sender, RoutedEventArgs e)
    {
        VisibleValue.Text = Hidden.Password;
        Hidden.Visibility = Visibility.Collapsed;
        VisibleValue.Visibility = Visibility.Visible;
    }
    void HideValue(object sender, RoutedEventArgs e)
    {
        Hidden.Password = VisibleValue.Text;
        VisibleValue.Clear();
        VisibleValue.Visibility = Visibility.Collapsed;
        Hidden.Visibility = Visibility.Visible;
    }
    void Commit(MaskItem? entry)
    {
        try { Masks.Replace(this, Current, entry); }
        catch (MaskConflict ex) { Message.Text = ex.Message; return; }
        catch (OperationCanceledException) { Message.Text = "保存をキャンセルしました。"; return; }
        catch (Exception) { Message.Text = "保存できませんでした。以前の設定を維持します。"; return; }
        ItemsList.ItemsSource = Masks.Items;
        NewItem(this, new RoutedEventArgs());
        Message.Text = entry == null ? "削除しました。" : "登録内容を反映しました。";
    }
    void KindChanged(object sender, RoutedEventArgs e)
    {
        if (Persist == null) return;
        var kind = (MaskKind)Category.SelectedIndex;
        Persist.IsEnabled = kind != MaskKind.Temporary;
        Persist.IsChecked = false;
        Persist.Content = kind switch {
            MaskKind.Temporary => "一時機密はメモリのみ",
            MaskKind.Secret => "次回も使う（マスターパスワード＋Windows 暗号化）",
            _ => "次回も使う（Windows 暗号化・秘密の値は入力しないでください）"
        };
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var value = Reveal.IsChecked == true ? VisibleValue.Text : Hidden.Password;
        if (Masks.Sharing && Current != null) value = Current.Value;
        if (value.Length == 0 || Masks.Items.Any(i => i != Current && i.Value == value && (i.Kind == MaskKind.Prefix) == (Category.SelectedIndex == (int)MaskKind.Prefix)))
        { Message.Text = "空欄または登録済みの文字列です。"; return; }
        var kind = (MaskKind)Category.SelectedIndex;
        if (kind == MaskKind.Prefix && (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl)))
        { Message.Text = "開始文字列は改行を含めず128文字以内で入力してください。"; return; }
        Commit(new(value, Note.Text, kind != MaskKind.Temporary && Persist.IsChecked == true, kind));
    }
    void Delete(object sender, RoutedEventArgs e)
    {
        if (!Masks.Sharing && Current != null && MessageBox.Show(this, "この登録を削除しますか？", "マスク管理",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes) Commit(null);
    }
}
