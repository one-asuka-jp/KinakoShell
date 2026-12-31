using System.IO;

namespace KinakoShell;

internal sealed class MaskConflict() : IOException("別の起動環境でマスク設定が変更されました。再起動して最新の設定を確認してください。");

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

    public void Save(byte[] encrypted)
    {
        using var exclusive = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        Verify();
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
