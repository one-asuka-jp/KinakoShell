using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace KinakoShell;

// This index stores keyed digests only. Positions refer to the current frame.
internal sealed class SessionMatcher : IDisposable
{
    internal readonly record struct Tag(ulong A, ulong B, ulong C, ulong D);
    internal sealed record Rule(Tag Full, string Kind, HashSet<Tag> Windows, HashSet<Tag> Tails, HashSet<int> Sizes);
    HMACSHA256? mac;
    internal bool HasKey => mac != null;
    static HMACSHA256 CreateMac()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        try { return new HMACSHA256(key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    readonly Dictionary<Tag,string> windows = new();
    readonly HashSet<Tag> tails = new();
    readonly HashSet<Tag> identifiers = new();
    readonly HashSet<int> sizes = new();
    bool disposed;

    Tag Hash(ReadOnlySpan<char> text)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Span<byte> digest = stackalloc byte[32];
        mac ??= CreateMac();
        if (!mac.TryComputeHash(MemoryMarshal.AsBytes(text), digest, out _)) throw new CryptographicException();
        return MemoryMarshal.Read<Tag>(digest);
    }

    // Count Unicode scalar values rather than UTF-16 code units.
    static int[] Boundaries(string s)
    {
        var offsets = new List<int>(s.Length + 1) { 0 };
        foreach (var rune in s.EnumerateRunes()) offsets.Add(offsets[^1] + rune.Utf16SequenceLength);
        return offsets.ToArray();
    }

    public Rule Register(string text, string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var rule = new Rule(Hash(text), kind, new(), new(), new());
        foreach (var value in LiveMask.Variants(text).Distinct(StringComparer.Ordinal))
        {
            if (value.Length == 0) continue;
            var b = Boundaries(value);
            int n = Math.Min(8,b.Length - 1);
            rule.Sizes.Add(n);
            for (int i = 0; i + n < b.Length; i++)
                rule.Windows.Add(Hash(value.AsSpan(b[i], b[i+n]-b[i])));
            for (int i = 1; i < n; i++) rule.Tails.Add(Hash(value.AsSpan(0,b[i])));
        }
        return rule;
    }

    public bool Same(Rule? rule, string text) => rule != null && rule.Full == Hash(text);
    public bool ExactIdentifier(string text) => identifiers.Count > 0 && identifiers.Contains(Hash(text));

    public void Reset(IEnumerable<Rule> rules)
    {
        windows.Clear(); tails.Clear(); identifiers.Clear(); sizes.Clear();
        foreach (var rule in rules)
        {
            if (rule.Kind == "IDENTIFIER") identifiers.Add(rule.Full);
            foreach (var tag in rule.Windows)
                if (!windows.TryAdd(tag,rule.Kind) && rule.Kind != "IDENTIFIER") windows[tag] = rule.Kind;
            tails.UnionWith(rule.Tails);
            sizes.UnionWith(rule.Sizes);
        }
    }

    public bool Scan(string text, List<int>? map = null, int[]? delta = null, string?[]? kinds = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (sizes.Count == 0 || text.Length == 0) return false;
        var b = Boundaries(text);
        bool matched = false;
        void Mark(int start, int end, string kind)
        {
            matched = true;
            int at = map?[start] ?? start;
            delta![at]++;
            delta[(map?[end-1] ?? end-1)+1]--;
            if (kinds![at] == null || LiveMask.CanNumber(kinds[at]!)) kinds[at] = kind;
        }
        foreach (int n in sizes)
            for (int i = 0; i + n < b.Length; i++)
            {
                var tag = Hash(text.AsSpan(b[i], b[i+n]-b[i]));
                if (!windows.TryGetValue(tag, out var kind)) continue;
                if (delta == null) return true;
                Mark(b[i], b[i+n], kind);
            }
        if (delta != null)
            for (int i = Math.Max(0,b.Length-8); i < b.Length-1; i++)
                if (tails.Contains(Hash(text.AsSpan(b[i]))))
                {
                    Mark(b[i],text.Length,"SECRET");
                    break;
                }
        return matched;
    }

    public void Dispose()
    {
        Reset([]);
        mac?.Dispose();
        mac = null;
        disposed = true;
    }
}
