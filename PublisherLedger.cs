using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using Registration = KinakoShell.LiveReceiver.Registration;

namespace KinakoShell;

internal sealed class PublisherLedger : IDisposable
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolderOption.Create), "KinakoShell");
    static readonly string FileName = Path.Combine(Root, "publisher-ledger.json");
    internal const int HistoryLimit = 4096;
    readonly FileStream lease;
    public record Change(DateTimeOffset At, string Fingerprint, string Action);
    record Data(Dictionary<string,Registration> Keys, Dictionary<string,string> Imports, List<Change> History);
    Data data;
    public Dictionary<string,Registration> Snapshot() => new(data.Keys);
    public Dictionary<string,string> Banned() => data.Keys.Where(x=>x.Value.Policy=="banned")
        .ToDictionary(x=>x.Key,x=>x.Value.Name);

    public PublisherLedger()
    {
        Directory.CreateDirectory(Root);
        lease = File.Open(FileName+".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            try { data = JsonSerializer.Deserialize<Data>(File.ReadAllBytes(FileName)) ?? throw new InvalidDataException(); }
            catch (FileNotFoundException) when (!File.Exists(FileName+".bak")) { data = new(new(),new(),new()); }
            if (data.Imports == null || data.History == null || !LiveReceiver.ValidKeys(data.Keys))
                throw new InvalidDataException(Ui.Get("InvalidPublisherLedgerFormat"));
            Import("local", LiveReceiver.LegacyKeys());
        }
        catch { Dispose(); throw; }
    }

    static int Rank(string policy) => policy switch { "revoked"=>3, "banned"=>2, _=>1 };
    public void Import(string source, Dictionary<string,Registration> old)
    {
        if (!LiveReceiver.ValidKeys(old)) throw new InvalidDataException(Ui.Get("InvalidLegacyLedgerFormat"));
        string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(old)));
        if (data.Imports.GetValueOrDefault(source)==digest) return;
        foreach (var (key,value) in old)
            if (!data.Keys.TryGetValue(key,out var existing) || Rank(value.Policy)>Rank(existing.Policy))
                data.Keys[key]=value;
        data.Imports[source]=digest;
        Commit();
    }

    public void Record(LiveReceiver.Decision d, bool test = false)
    {
        var old = data.Keys.GetValueOrDefault(d.Fingerprint);
        if (old?.Policy=="revoked" || ((d.Action is "unban" or "revoke") && old?.Policy!="banned"))
            throw new InvalidOperationException(Ui.Get("CheckTheKeyStatus"));
        switch (d.Action)
        {
            case "register" or "registerApprove" when !test && old?.Policy!="banned":
                data.Keys[d.Fingerprint]=new(d.Name,"known"); break;
            case "ban": case "revoke":
                data.Keys[d.Fingerprint]=new(old?.Name ?? "",d.Action=="ban"?"banned":"revoked"); break;
            case "unban": data.Keys[d.Fingerprint]=new(old!.Name,"known"); break;
        }
        data.History.Add(new(DateTimeOffset.UtcNow,d.Fingerprint,d.Action));
        Commit();
    }

    void Commit()
    {
        if (!LiveReceiver.ValidKeys(data.Keys)) throw new InvalidDataException(Ui.Get("CheckTheLedgerFormat"));
        if (data.History.Count > HistoryLimit)
            data.History.RemoveRange(0, data.History.Count - HistoryLimit);
        var tmp = FileName+"."+Guid.NewGuid().ToString("N");
        try
        {
            using (var stream=File.Open(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream,data);
                stream.Flush(true);
            }
            // Never silently restore an older authorization policy.
            if (File.Exists(FileName)) File.Replace(tmp, FileName, FileName+".bak");
            else File.Move(tmp, FileName);
        }
        finally { File.Delete(tmp); }
    }
    public void Dispose() => lease.Dispose();
}
