using Microsoft.AspNetCore.Http;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KinakoShell;

internal sealed partial class LiveReceiver
{
    internal record Decision(string Fingerprint, string Action, string Name = "", bool Test = false);
    internal record Registration(string Name, string Policy);
    readonly Dictionary<string, (DateTimeOffset Until, string Origin)> challenges = new();
    readonly Dictionary<string, int> epochs = new();
    static readonly string registryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "KinakoShell", "viewer-keys.json");
    Dictionary<string, Registration> registry = new();
    int failures;

    internal static Dictionary<string,Registration> LegacyKeys()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string,Registration>>(File.ReadAllBytes(registryPath))
            ?? throw new InvalidDataException(Ui.Get("LegacyKeysUnreadable")); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    internal static bool ValidKeys(Dictionary<string,Registration>? keys) => keys != null && keys.All(x =>
        x.Key.Length == 64 && x.Key.All(Uri.IsHexDigit) && x.Key == x.Key.ToUpperInvariant() &&
        x.Value is { Policy: "known" or "banned" or "revoked", Name.Length: <= 40 } &&
        x.Value.Name.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c)));

    // Session copy only. Durable writes belong to the publisher.
    void Save(string fingerprint, Registration entry) => registry[fingerprint] = entry;

    readonly Queue<DateTimeOffset> newKeys = new();
    readonly Queue<(DateTimeOffset At, string Origin)> issued = new();
    readonly Dictionary<string,Viewer> rejected = new();

    void PruneViewers(DateTimeOffset now)
    {
        for (int i = viewers.Count - 1; i >= 0; i--)
        {
            var v = viewers[i];
            if (v.Active != 0 || connections.ContainsValue(v.Fingerprint)) continue;
            if (v.State == "rejected")
            {
                // Keep the denial for this session even after removing the row.
                if (rejected.Count >= 256) continue;
                rejected[v.Fingerprint] = v;
            }
            else if (v.State != "unknown" || now - v.Last < TimeSpan.FromMinutes(5)) continue;
            viewers.RemoveAt(i);
            epochs.Remove(v.Fingerprint);
        }
    }
    static bool Admit(Queue<DateTimeOffset> times, int limit, int seconds)
    {
        var now = DateTimeOffset.UtcNow;
        while (times.TryPeek(out var then) && (now - then).TotalSeconds >= seconds) times.Dequeue();
        if (times.Count >= limit) return false;
        times.Enqueue(now);
        return true;
    }

    IResult Challenge(HttpContext context)
    {
        lock (gate)
        {
            Expire();
            if (sessionId == null) return Results.Unauthorized();
            var now = DateTimeOffset.UtcNow;
            foreach (var item in challenges.Where(x => x.Value.Until <= now).ToArray()) challenges.Remove(item.Key);
            // Serve terminates HTTPS locally. Forwarded addresses are only a quota hint.
            var peer = context.Connection.RemoteIpAddress;
            var origin = peer?.ToString() ?? "local";
            if (peer != null && System.Net.IPAddress.IsLoopback(peer) && Source(context).Address is { Length: > 0 } address)
                origin = System.Net.IPAddress.Parse(address).MapToIPv6().ToString();
            while (issued.TryPeek(out var first) && now - first.At >= TimeSpan.FromSeconds(10)) issued.Dequeue();
            if (challenges.Count >= 256 || issued.Count >= 120 ||
                issued.Count(x => x.Origin == origin) >= 60 ||
                challenges.Values.Count(x => x.Origin == origin) >= 64) return Results.StatusCode(429);
            issued.Enqueue((now, origin));
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            challenges[nonce] = (now.AddSeconds(30), origin);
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
        if (!challenges.Remove(nonce, out var expiry) || expiry.Until <= DateTimeOffset.UtcNow ||
            Verify(context, nonce, sessionId, source.Label, message) is not string hash)
        {
            failures++;
            return 401;
        }
        fingerprint = hash;
        if (rejected.ContainsKey(hash)) return 403;
        var viewer = viewers.FirstOrDefault(v => v.Fingerprint == hash);
        if (viewer?.State == "unknown") viewers[viewers.IndexOf(viewer)] = viewer with { Last = DateTimeOffset.UtcNow };
        if (viewer == null)
        {
            if (viewers.Count >= 32) return 429;
            registry.TryGetValue(hash, out var entry);
            var state = entry?.Policy is "revoked" or "banned" ? entry.Policy :
                string.IsNullOrEmpty(entry?.Name) ? "unknown" : "pending";
            if (state == "unknown" && (viewers.Count >= 24 || !Admit(newKeys, 6, 60))) return 429;
            var requestedAt = DateTimeOffset.UtcNow;
            viewer = new Viewer(source.Login, source.Address, requestedAt, 0, 0, 0,
                false, $"V{++viewerNumber:D3}", source.Label, hash, state, entry?.Name ?? "", RequestedAt: requestedAt);
            viewers.Add(viewer);
            epochs[hash] = 0;
        }
        context.Response.Headers["X-Kinako-Viewer-Code"] = viewer.Code;
        if (viewer.State != "approved") return viewer.State is "pending" or "unknown" ? 202 : 403;
        return blocked && !chatOnly ? 423 : 200;
    }

    internal Dictionary<string,string>? Blacklist(string session)
    {
        lock (gate)
        {
            Expire();
            if (sessionId == null || session != sessionId) return null;
            return registry.Where(x => x.Value.Policy == "banned")
                .ToDictionary(x => x.Key, x => x.Value.Name);
        }
    }

    public bool Manage(string session, Decision decision)
    {
        lock (gate)
        {
            Expire();
            if (sessionId == null || sessionId != session) return false;
            int i = viewers.FindIndex(v => v.Fingerprint == decision.Fingerprint);
            if (i < 0)
            {
                if (decision.Fingerprint != null && rejected.TryGetValue(decision.Fingerprint, out var denied) && decision.Action is "allowAgain" or "restore" or "ban")
                {
                    if (decision.Action == "ban")
                        Save(decision.Fingerprint, new(registry.GetValueOrDefault(decision.Fingerprint)?.Name ?? "", "banned"));
                    if (decision.Action == "restore")
                    {
                        if (viewers.Count >= 32) return false;
                        viewers.Add(denied with { State = denied.Name.Length == 0 ? "unknown" : "pending",
                            Last = denied.Name.Length == 0 ? DateTimeOffset.UtcNow : denied.Last, ApprovedAt = null });
                        epochs[decision.Fingerprint] = 0;
                    }
                    rejected.Remove(decision.Fingerprint);
                    return true;
                }
                if (decision.Action is not ("unban" or "revoke") || string.IsNullOrEmpty(decision.Fingerprint) ||
                    !registry.TryGetValue(decision.Fingerprint, out var saved) || saved.Policy != "banned") return false;
                Save(decision.Fingerprint, new(saved.Name, decision.Action == "revoke" ? "revoked" : "known"));
                return true;
            }
            var v = viewers[i];
            if (v.State == "revoked") return false;
            string name = v.Name;
            string state;
            switch (decision.Action)
            {
                case "register" when v.State is "pending" or "approved":
                case "register" or "registerApprove" when v.State == "unknown":
                    name = decision.Name?.Trim() ?? "";
                    if (name.Length is < 1 or > 40 || name.Any(c => !char.IsLetterOrDigit(c) && !" ._-".Contains(c))) return false;
                    if (!decision.Test) Save(v.Fingerprint, new(name, "known"));
                    v = v with { Test = decision.Test };
                    if (v.State != "unknown")
                    {
                        // A name change must not reset approval, counters or active streams.
                        viewers[i] = v with { Name = name };
                        return true;
                    }
                    state = decision.Action == "registerApprove" ? "approved" : "pending";
                    break;
                case "approve" when v.State == "pending": state = "approved"; break;
                case "reject" when v.State is "pending" or "unknown" or "approved": state = "rejected"; break;
                case "allowAgain" or "restore" when v.State == "rejected":
                    state = name.Length == 0 ? "unknown" : "pending";
                    break;
                case "disconnect" when v.State == "approved": state = "pending"; break;
                case "ban" when v.State != "banned":
                    Save(v.Fingerprint, new(name, "banned"));
                    state = "banned";
                    break;
                case "unban" when v.State == "banned":
                    Save(v.Fingerprint, new(name, "known"));
                    state = name.Length == 0 ? "unknown" : "pending";
                    break;
                case "revoke" when v.State == "banned":
                    Save(v.Fingerprint, new(name, "revoked"));
                    state = "revoked";
                    break;
                default: return false;
            }
            CancelStreams(v.Fingerprint);
            epochs[v.Fingerprint]++;
            streams -= v.Active;
            viewers[i] = v with { Name = name, State = state, Active = 0,
                ApprovedAt = state == "approved" ? DateTimeOffset.UtcNow : decision.Action == "restore" ? null : v.ApprovedAt };
            return true;
        }
    }
}
