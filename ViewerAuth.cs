using Microsoft.AspNetCore.Http;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KinakoShell;

internal sealed partial class LiveReceiver
{
    internal record Decision(string Fingerprint, string Action, string Name = "");
    internal record Registration(string Name, string Policy);
    readonly Dictionary<string, DateTimeOffset> challenges = new();
    readonly Dictionary<string, int> epochs = new();
    readonly string registryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "KinakoShell", "viewer-keys.json");
    Dictionary<string, Registration> registry = new();
    int failures;

    void LoadKeys()
    {
        if (File.Exists(registryPath))
            registry = JsonSerializer.Deserialize<Dictionary<string, Registration>>(File.ReadAllText(registryPath))
                ?? throw new InvalidDataException("鍵台帳を読み込めません");
    }

    void Save(string fingerprint, Registration entry)
    {
        var next = new Dictionary<string, Registration>(registry) { [fingerprint] = entry };
        Directory.CreateDirectory(Path.GetDirectoryName(registryPath)!);
        var tmp = registryPath + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, JsonSerializer.Serialize(next));
        File.Move(tmp, registryPath, true);
        registry = next;
    }

    readonly Queue<DateTimeOffset> newKeys = new(), issued = new();
    static bool Admit(Queue<DateTimeOffset> times, int limit, int seconds)
    {
        var now = DateTimeOffset.UtcNow;
        while (times.TryPeek(out var then) && (now - then).TotalSeconds >= seconds) times.Dequeue();
        if (times.Count >= limit) return false;
        times.Enqueue(now);
        return true;
    }

    IResult Challenge()
    {
        lock (gate)
        {
            Expire();
            if (sessionId == null) return Results.Unauthorized();
            var now = DateTimeOffset.UtcNow;
            foreach (var item in challenges.Where(x => x.Value <= now).ToArray()) challenges.Remove(item.Key);
            if (challenges.Count >= 256 || !Admit(issued, 120, 10)) return Results.StatusCode(429);
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            challenges[nonce] = now.AddSeconds(30);
            return Results.Json(new { session = sessionId, nonce });
        }
    }

    static string? Verify(HttpContext context, string nonce, string session, string label, string? message)
    {
        var h = context.Request.Headers;
        try
        {
            var pub = Convert.FromBase64String(h["X-Kinako-Key"].ToString());
            var sig = Convert.FromBase64String(h["X-Kinako-Signature"].ToString());
            if (pub.Length != 64 || sig.Length != 64) return null;
            using var key = ECDsa.Create(new ECParameters {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = pub[..32], Y = pub[32..] }
            });
            var data = Encoding.UTF8.GetBytes($"KinakoShell/2\n{session}\n{nonce}\n{context.Request.Method}\n{context.Request.Path}\n{label}" + (message == null ? "" : "\n" + message));
            return key.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? Convert.ToHexString(SHA256.HashData(pub)) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return null; }
    }

    // Called under gate, together with the corresponding read or stream registration.
    int Authorize(HttpContext context, out string fingerprint, string? message = null, bool chatOnly = false)
    {
        Expire();
        fingerprint = "";
        if (sessionId == null) return 401;
        string nonce = context.Request.Headers["X-Kinako-Nonce"].ToString();
        var source = Source(context);
        if (!challenges.Remove(nonce, out var expiry) || expiry <= DateTimeOffset.UtcNow ||
            Verify(context, nonce, sessionId, source.Label, message) is not string hash)
        {
            failures++;
            return 401;
        }
        fingerprint = hash;
        var viewer = viewers.FirstOrDefault(v => v.Fingerprint == hash);
        if (viewer == null)
        {
            if (viewers.Count >= 32) return 429;
            registry.TryGetValue(hash, out var entry);
            var state = entry?.Policy is "revoked" or "banned" ? entry.Policy :
                string.IsNullOrEmpty(entry?.Name) ? "unknown" : "pending";
            if (state == "unknown" && (viewers.Count >= 24 || !Admit(newKeys, 6, 60))) return 429;
            viewer = new Viewer(source.Login, source.Address, DateTimeOffset.UtcNow, 0, 0, 0,
                source.Test, $"V{++viewerNumber:D3}", source.Label, hash, state, entry?.Name ?? "");
            viewers.Add(viewer);
            epochs[hash] = 0;
        }
        context.Response.Headers["X-Kinako-Viewer-Code"] = viewer.Code;
        if (viewer.State != "approved") return viewer.State is "pending" or "unknown" ? 202 : 403;
        return blocked && !chatOnly ? 423 : 200;
    }

    public bool Manage(string session, Decision decision)
    {
        lock (gate)
        {
            Expire();
            if (sessionId == null || sessionId != session) return false;
            int i = viewers.FindIndex(v => v.Fingerprint == decision.Fingerprint);
            if (i < 0) return false;
            var v = viewers[i];
            if (v.State == "revoked") return false;
            string name = v.Name;
            string state;
            switch (decision.Action)
            {
                case "register" when v.State == "unknown":
                    name = decision.Name?.Trim() ?? "";
                    if (name.Length is < 1 or > 40 || name.Any(c => !char.IsLetterOrDigit(c) && !" ._-".Contains(c))) return false;
                    if (!v.Test) Save(v.Fingerprint, new(name, "known"));
                    state = "pending";
                    break;
                case "approve" when v.State == "pending": state = "approved"; break;
                case "reject" when v.State is "pending" or "unknown": state = "rejected"; break;
                case "disconnect" when v.State == "approved": state = "pending"; break;
                case "ban" when v.State != "banned":
                    Save(v.Fingerprint, new(name, "banned"));
                    state = "banned";
                    break;
                case "unban" when v.State == "banned":
                    Save(v.Fingerprint, new(name, "known"));
                    state = name.Length == 0 ? "unknown" : "pending";
                    break;
                case "revoke":
                    Save(v.Fingerprint, new(name, "revoked"));
                    state = "revoked";
                    break;
                default: return false;
            }
            CancelStreams(v.Fingerprint);
            epochs[v.Fingerprint]++;
            streams -= v.Active;
            viewers[i] = v with { Name = name, State = state, Active = 0 };
            return true;
        }
    }
}
