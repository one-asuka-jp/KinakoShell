using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace KinakoShell;

internal enum MaskKind { Temporary, Secret, Identifier, Prefix }
internal record MaskStore(MaskItem[] Standard, SealedMasks? Vault);
internal record MaskItem(string Value, string Note, bool Persist, MaskKind Kind = MaskKind.Temporary, bool Manual = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public SessionMatcher.Rule? Rule { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Imported { get; init; }
    public string Hint => Kind switch
    {
        MaskKind.Prefix => Ui.Get("Prefix") + Value,
        MaskKind.Identifier => Ui.Get("ID"),
        MaskKind.Secret => Ui.Get("Secret"),
        _ => Ui.Get("Temp")
    };
    public string Duration => Persist ? (Kind == MaskKind.Secret ? Ui.Get("MasterDPAPI") : "DPAPI") : Ui.Get("UntilExit");
    public override string ToString() => Hint;
}

internal static class Masks
{
    static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KinakoShell", "masks.dpapi");
    static List<MaskItem>? items;
    static MaskManager? manager;
    static readonly MaskFile storeFile = new(FileName);
    static readonly MaskFile prefixFile = new(Path.ChangeExtension(FileName, ".prefixes"));
    static SessionMatcher matcher = new();
    public static void VerifyStore()
    {
        storeFile.Verify();
        prefixFile.Verify();
        StyleFile.Verify();
        AddressFile.Verify();
        FieldFile.Verify();
        V6File.Verify();
    }
    public static bool Same(MaskItem entry, string value) => matcher.Same(entry.Rule, value);
    static MaskItem Encode(MaskItem item)
    {
        if (item.Kind == MaskKind.Prefix || item.Rule != null) return item;
        string type = item.Manual ? "MANUAL" : item.Kind == MaskKind.Identifier ? "IDENTIFIER" : "SECRET";
        return item with { Value = "", Rule = matcher.Register(item.Value,type) };
    }
    public static long Revision { get; private set; }
    public static event Action? FilterFailed;
    static void Reindex()
    {
        matcher.Reset(Items.Select(i => i.Rule).OfType<SessionMatcher.Rule>());
        Revision++;
    }
    static void Release()
    {
        matcher.Dispose();
        matcher = new();
        MaskSession.Clear(ref items, ref masterKey, ref salt);
    }

    public static bool CheckExport(Window owner, System.Windows.Controls.TextBox editor, Action<string,int>? audit = null, bool review = false)
    {
        if (!Ready(owner)) return false;
        string text = editor.Text;
        if (text.Length > LiveMask.Limit)
        {
            MessageBox.Show(owner, Ui.Get("CheckUpToCharactersAtOnce"));
            return false;
        }
        int spans = 0;
        string safe;
        try { safe = Filter(text, report: n => spans = n); }
        catch
        {
            MessageBox.Show(owner, Ui.Get("MaskFailed"));
            return false;
        }
        if (safe == text || (review && safe.Replace("\r\n", "\n") == text.Replace("\r\n", "\n"))) return true;
        audit?.Invoke("公開前の機密候補検出", spans);
        if (MessageBox.Show(owner, Ui.Get("PublishingPausedBecausePossibleSecretsWere"),
            Ui.Get("PrePublicationCheck"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            editor.SelectAll();
            editor.SelectedText = safe;
            audit?.Invoke("公開前の自動マスク適用", spans);
        }
        return false;
    }

    static readonly MaskPreference StyleFile = new(Path.ChangeExtension(FileName, ".display"));
    public static MaskLabels Labels { get; private set; } = new(ReadStyle());

    static readonly MaskPreference AddressFile = new(Path.ChangeExtension(FileName, ".ipv4"));
    public static bool MaskIPv4 { get; private set; } = AddressFile.Value != null;

    static readonly MaskPreference FieldFile = new(Path.ChangeExtension(FileName, ".fields"));
    public static bool MaskFields { get; private set; } = FieldFile.Value != null;

    static readonly MaskPreference V6File = new(Path.ChangeExtension(FileName, ".ipv6"));
    public static bool MaskIPv6 { get; private set; } = V6File.Value != null;
    internal enum Detection { Fields, IPv4, IPv6 }
    public static void SetDetection(Detection option, bool enabled)
    {
        var file = option switch { Detection.Fields => FieldFile, Detection.IPv6 => V6File, _ => AddressFile };
        file.Save(enabled ? "enabled"u8.ToArray() : null);
        if (option == Detection.Fields) MaskFields = enabled;
        else if (option == Detection.IPv6) MaskIPv6 = enabled;
        else MaskIPv4 = enabled;
        Revision++;
    }

    static MaskLabelMode ReadStyle()
    {
        if (StyleFile.Value == null) return MaskLabelMode.Typed;
        return System.Text.Encoding.UTF8.GetString(StyleFile.Value).Trim() switch
        {
            "Typed" or "Numbered" => MaskLabelMode.Typed,
            _ => MaskLabelMode.Plain
        };
    }

    public static void SetStyle(MaskLabelMode mode)
    {
        var saved = mode == MaskLabelMode.Numbered ? MaskLabelMode.Typed : mode;
        StyleFile.Save(System.Text.Encoding.UTF8.GetBytes(saved.ToString()));
        Labels.SetMode(mode);
        Revision++;
    }

    static readonly MaskLabels OutsideSession = new();

    public static string Filter(string text, bool clipped = false, Action<int>? report = null)
    {
        try
        {
            return LiveMask.Filter(text, [],
                Items.Where(x => x.Kind == MaskKind.Prefix).Select(x => x.Value), clipped, report,
                !Sharing && Labels.Mode == MaskLabelMode.Numbered ? OutsideSession : Labels, maskIPv4: MaskIPv4, maskFields: MaskFields, matcher: matcher, maskIPv6: MaskIPv6);
        }
        catch
        {
            FilterFailed?.Invoke();
            throw;
        }
    }

    static bool sharing;
    public static bool Sharing
    {
        get => sharing;
        set
        {
            if (sharing == value) return;
            sharing = value;
            Revision++;
            Labels.Retire();
            Labels = new(Labels.Mode);
            if (value) manager?.UpdateLocks();
            else
            {
                Legacy = false;
                Release();
                manager?.DiscardAndClose();
            }
        }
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
                if (Legacy) MessageBox.Show(owner, Ui.Get("OlderEntriesStillUseDPAPIIn"));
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

                    }
                    finally { CryptographicOperations.ZeroMemory(key); }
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
        try
        {
            if (items == null)
            {
                try
                {
                    items = Load(owner).Select(i => Encode(i) with { Imported = true }).ToList();
                    if (prefixFile.Load() is { } encrypted)
                    {
                        var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                        try
                        {
                            var prefixes = JsonSerializer.Deserialize<MaskItem[]>(bytes) ?? throw new InvalidDataException();
                            if (prefixes.Any(i => i.Kind != MaskKind.Prefix || !i.Persist || string.IsNullOrEmpty(i.Value)))
                                throw new InvalidDataException();
                            items.AddRange(prefixes);
                        }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                    Reindex();
                }
                catch
                {
                    Release();
                    throw;
                }
            }
            VerifyStore();
            return true;
        }
        catch (MaskConflict ex) { MessageBox.Show(owner, ex.Message); return false; }
        catch (OperationCanceledException) { return false; }
        catch (Exception)
        {
            MessageBox.Show(owner, Ui.Get("CannotOpenMasksCheckTheMaster"));
            return false;
        }
    }

    public static void Remember(string value)
    {
        var item = Items.FirstOrDefault(i => Same(i, value));
        if (item == null)
        {
            item = Encode(new(value, Ui.Get("ManualMask"), false, Manual: true));
            items!.Add(item);
            Reindex();
        }
        manager?.Reflect(item);
    }

    public static void Replace(Window owner, MaskItem? old, MaskItem? entry)
    {
        var list = Items.ToList();
        if (old != null) list.Remove(old);
        if (old?.Imported == true || entry is { Persist: true, Kind: not MaskKind.Prefix })
            throw new InvalidOperationException();
        if (entry != null) list.Add(Encode(entry));
        if (old?.Persist == true || entry?.Persist == true)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            VerifyStore();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(list.Where(i => i.Persist && !i.Imported).ToArray());
            try { prefixFile.Save(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        items = list;
        Reindex();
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
        LabelStyle.SelectedIndex = (int)Masks.Labels.Mode;
        LabelStyle.SelectionChanged += (_,_) =>
        {
            int index = LabelStyle.SelectedIndex;
            if (index < 0 || index == (int)Masks.Labels.Mode) return;
            if (index == (int)MaskLabelMode.Numbered &&
                MessageBox.Show(this, Ui.Get("ConfirmIdentifierNumbers"), Ui.Get("MaskLabelStyle"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                LabelStyle.SelectedIndex = (int)Masks.Labels.Mode;
                return;
            }
            try { Masks.SetStyle((MaskLabelMode)index); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LabelStyle.SelectedIndex = (int)Masks.Labels.Mode;
                MessageBox.Show(this, ex is MaskConflict ? ex.Message : Ui.Get("SaveFailedPreviousSettingsRetained"));
            }
        };
        void BindOption(System.Windows.Controls.CheckBox option, Masks.Detection detection)
        {
            bool CurrentValue() => detection switch { Masks.Detection.Fields => Masks.MaskFields, Masks.Detection.IPv6 => Masks.MaskIPv6, _ => Masks.MaskIPv4 };
            option.IsChecked = CurrentValue();
            option.Click += (_,_) =>
            {
                bool enabled = option.IsChecked == true;
                if (!enabled && Masks.Sharing &&
                    MessageBox.Show(this, Ui.Get("ConfirmDisableDetection"), option.Content.ToString(),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    option.IsChecked = CurrentValue();
                    return;
                }
                try { Masks.SetDetection(detection, enabled); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(this, ex is MaskConflict ? ex.Message : Ui.Get("SaveFailedPreviousSettingsRetained"));
                }
                option.IsChecked = CurrentValue();
            };
        }
        BindOption(IPv4Option, Masks.Detection.IPv4);
        BindOption(IPv6Option, Masks.Detection.IPv6);
        BindOption(FieldOption, Masks.Detection.Fields);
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
            0 => Ui.Get("SelectTextInTheMonitorOr"),
            > 24000 => Ui.Get("SelectUpToCharacters"),
            _ when available => Ui.Get("SelectedNCharactersAppliedToTarget", value.Length),
            _ => Ui.Get("SelectedNCharactersChooseUseSelection", value.Length)
        };
    }

    void CopySelection(object sender, RoutedEventArgs e)
    {
        if (selection.Length is 0 or > 24000) return;
        var found = Masks.Items.FirstOrDefault(x => Masks.Same(x, selection));
        if (found != null) { Reflect(found); return; }
        if (Current == null && (Note.Text.Length > 0 || Hidden.Password.Length > 0 && Hidden.Password != mirrored) &&
            MessageBox.Show(this, Ui.Get("ReplaceYourCurrentInputWithThe"), Ui.Get("MasksAlt"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        NewItem(sender, e);
        Hidden.Password = selection;
        Note.Focus();
        Message.Text = Ui.Get("SelectionImportedAddANoteAnd");
    }

    internal void Reflect(MaskItem item)
    {
        if (Masks.Same(item, selection)) { selection = ""; UseSelection.IsEnabled = false; }
        if (Masks.Same(item, Hidden.Password) || Masks.Same(item, VisibleValue.Text))
        {
            VisibleValue.Clear();
            Hidden.Clear();
            mirrored = null;
            Reveal.IsChecked = false;
        }
        Lists.SelectedIndex = 1;
        ItemsList.Items.Refresh();
        // Preserve unrelated edits while the live monitor updates the list.
        if (Current == null && Note.Text.Length == 0 && (Hidden.Password.Length == 0 || Hidden.Password == mirrored) && VisibleValue.Text.Length == 0)
            ItemsList.SelectedItem = item;
        ItemsList.ScrollIntoView(item);
        Message.Text = Ui.Get("ManualMaskAddedToTheList");
    }

    private void CloseManager(object sender, RoutedEventArgs args) => Close();

    internal void DiscardAndClose()
    {
        selection = "";
        mirrored = null;
        ItemsList.ItemsSource = null;
        VisibleValue.Clear();
        Hidden.Clear();
        Note.Clear();
        Close();
    }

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
        Category.IsEnabled = item == null;
        Apply.Content = item == null ? Ui.Get("Register") : Ui.Get("Update");
        Apply.IsEnabled = item?.Imported != true;
        Remove.IsEnabled = item != null && !item.Imported && !Masks.Sharing;
        bool locked = item != null;
        Reveal.IsEnabled = !locked;
        Note.IsReadOnly = item?.Imported == true;
        Persist.IsEnabled = !locked && Category.SelectedIndex == (int)MaskKind.Prefix;
        Hidden.IsEnabled = !locked;
        VisibleValue.IsReadOnly = locked;
        Message.Text = Masks.Sharing ? Ui.Get("WhileSharingYouCanAddMasks") : Ui.Get("ManualMasksAreKeptUntilExit");
    }
    void SelectItem(object sender, RoutedEventArgs e) => LoadItem();
    void NewItem(object sender, RoutedEventArgs e)
    {
        Lists.SelectedIndex = 1;
        ItemsList.SelectedIndex = -1;
        LoadItem();
        Hidden.Focus();
    }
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
        catch (OperationCanceledException) { Message.Text = Ui.Get("SaveCanceled"); return; }
        catch (Exception) { Message.Text = Ui.Get("SaveFailedPreviousSettingsRetained"); return; }
        selection = ""; mirrored = null; UseSelection.IsEnabled = false;
        ItemsList.ItemsSource = Masks.Items;
        NewItem(this, new RoutedEventArgs());
        Message.Text = entry == null ? Ui.Get("Deleted") : Ui.Get("ChangesApplied");
    }
    void KindChanged(object sender, RoutedEventArgs e)
    {
        if (Persist == null) return;
        var kind = (MaskKind)Category.SelectedIndex;
        Persist.IsEnabled = kind == MaskKind.Prefix && Current == null;
        Persist.IsChecked = false;
        Persist.Content = kind == MaskKind.Prefix ? Ui.Get("KeepForNextTimeWindowsEncryption") : Ui.Get("HmacSession");
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var value = Reveal.IsChecked == true ? VisibleValue.Text : Hidden.Password;
        if (Current is { } existing)
        {
            if (!existing.Imported) Commit(existing with { Note = Note.Text });
            return;
        }
        var kind = (MaskKind)Category.SelectedIndex;
        if (value.Length == 0 || Masks.Items.Any(i => kind == MaskKind.Prefix ?
            i.Kind == MaskKind.Prefix && i.Value == value : Masks.Same(i,value)))
        { Message.Text = Ui.Get("EnterANonEmptyValueThat"); return; }
        if (kind == MaskKind.Prefix && (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl)))
        { Message.Text = Ui.Get("EnterASingleLinePrefixOf"); return; }
        Commit(new(value, Note.Text, kind == MaskKind.Prefix && Persist.IsChecked == true, kind));
    }
    void Delete(object sender, RoutedEventArgs e)
    {
        if (!Masks.Sharing && Current != null && MessageBox.Show(this, Ui.Get("DeleteThisEntry"), Ui.Get("MasksAlt"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes) Commit(null);
    }
}
