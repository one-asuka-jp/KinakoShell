using System.IO;

namespace KinakoShell;

internal sealed class MaskConflict() : IOException(Ui.Get("AnotherInstanceChangedTheMasksRestart"));

internal sealed class MaskFile(string path)
{
    byte[]? snapshot;

    byte[]? Read()
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public byte[]? Load() => snapshot = Read();

    public void Verify()
    {
        var current = Read();
        if ((current == null) != (snapshot == null) || !current.AsSpan().SequenceEqual(snapshot))
            throw new MaskConflict();
    }

    public void Save(byte[]? encrypted)
    {
        using var exclusive = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        Verify();
        if (encrypted == null)
        {
            File.Delete(path);
            snapshot = null;
            return;
        }
        string tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, path, true);
            snapshot = encrypted;
        }
        finally { File.Delete(tmp); }
    }
}

// Release decrypted state only. The explicitly saved encrypted file stays intact.
internal static class MaskSession
{
    public static void Clear<T>(ref List<T>? entries, ref byte[]? key, ref byte[]? salt)
    {
        if (key != null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        key = salt = null;
        entries?.Clear();
        entries = null;
    }
}

// These settings are loaded once, before the first share. A stale instance must
// neither overwrite another instance's choice nor start with stale mask rules.
internal sealed class MaskPreference
{
    readonly MaskFile file;
    readonly string directory;
    readonly bool failed;
    public byte[]? Value { get; private set; }

    public MaskPreference(string path)
    {
        directory = Path.GetDirectoryName(path)!;
        file = new(path);
        try { Value = file.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
    }

    public void Verify()
    {
        if (failed) throw new MaskConflict();
        file.Verify();
    }

    public void Save(byte[]? value)
    {
        if (failed) throw new MaskConflict();
        Directory.CreateDirectory(directory);
        file.Save(value);
        Value = value;
    }
}
