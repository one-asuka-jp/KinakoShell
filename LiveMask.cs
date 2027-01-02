using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace KinakoShell;

internal enum MaskLabelMode { Plain, Typed, Numbered }
internal enum LiteralType { SECRET, IDENTIFIER, MANUAL }

// One instance per capture session. Never keep a second copy of the raw values.
internal sealed class MaskLabels(MaskLabelMode mode = MaskLabelMode.Typed)
{
    public MaskLabelMode Mode { get; private set; } = mode;

    public void SetMode(MaskLabelMode next)
    {
        lock (numbers)
        {
            if (Mode == MaskLabelMode.Numbered && next != Mode)
            {
                // Drop associations but never reuse a displayed number in this session.
                numbers.Clear();
                issued.Clear();
                ClearKey();
            }
            Mode = next;
        }
    }
    byte[]? salt;
    internal bool HasKey => salt != null;
    void ClearKey()
    {
        if (salt != null) CryptographicOperations.ZeroMemory(salt);
        salt = null;
    }
    readonly Dictionary<(string, string), int> numbers = new();
    readonly Dictionary<string, int> counts = new();
    readonly HashSet<string> issued = new();

    bool retired;
    public void Retire()
    {
        lock (numbers)
        {
            retired = true;
            ClearKey();
            numbers.Clear();
            counts.Clear();
            issued.Clear();
        }
    }

    public string Marker(string kind, string value)
    {
        lock (numbers) return CreateMarker(kind, value);
    }

    string CreateMarker(string kind, string value)
    {
        if (Mode == MaskLabelMode.Plain) return "[MASKED]";
        if (!retired && Mode == MaskLabelMode.Numbered && LiveMask.CanNumber(kind))
        {
            value = value.TrimEnd('\r');
            if (issued.Contains(value)) return value;
            byte[] bytes;
            if (kind == "IPV6")
            {
                if (!LiveMask.ParseIPv6(value, out var ip, out var zone)) return "[MASKED:IPV6]";
                bytes = new byte[16 + Encoding.UTF8.GetByteCount(zone)];
                ip.TryWriteBytes(bytes, out _);
                Encoding.UTF8.GetBytes(zone, bytes.AsSpan(16));
            }
            else bytes = Encoding.UTF8.GetBytes(value);
            string digest;
            try { digest = Convert.ToHexString(HMACSHA256.HashData(salt ??= RandomNumberGenerator.GetBytes(32), bytes)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            if (!numbers.TryGetValue((kind, digest), out int id))
            {
                // Bound memory use even in long-running, high-volume sessions.
                if (counts.Values.Sum() >= 4096) return $"[MASKED:{kind}]";
                numbers[(kind,digest)] = id = counts[kind] = counts.GetValueOrDefault(kind) + 1;
            }
            var token = $"[MASKED:{kind}_{id}]";
            issued.Add(token);
            return token;
        }
        return $"[MASKED:{kind}]";
    }
}

internal static class LiveMask
{
    public const int Limit = 24000;
    internal sealed record Preset(string Name, string Note, bool AllowNumbering = false);
    internal static readonly Preset[] Defaults =
    [
        new("Authorization", Ui.Get("HTTPAuthenticationHeader")), new("Proxy-Authorization", Ui.Get("ProxyAuthentication")),
        new("Cookie", Ui.Get("RequestCookie")), new("Set-Cookie", Ui.Get("ResponseCookie")),
        new("API_KEY", Ui.Get("APIKey")), new("API_TOKEN", Ui.Get("APIToken")),
        new("ACCESS_TOKEN", Ui.Get("AccessToken")), new("REFRESH_TOKEN", Ui.Get("RefreshToken")),
        new("ID_TOKEN", Ui.Get("IDToken")), new("TOKEN", Ui.Get("GenericToken")),
        new("PASSWORD", Ui.Get("Password")), new("PASSWD", Ui.Get("PasswordAlias")),
        new("PASSPHRASE", Ui.Get("Passphrase")), new("SECRET", Ui.Get("SecretValue")),
        new("CLIENT_SECRET", Ui.Get("OAuthClientSecret")),
        new("SECRET_KEY", Ui.Get("SigningOrEncryptionKey")), new("PRIVATE_KEY", Ui.Get("PrivateKeyAssignment")),
        new("AWS_SECRET_ACCESS_KEY", Ui.Get("AWSSecretAccessKey")),
        new("AWS_SESSION_TOKEN", Ui.Get("AWSSessionToken")),
        new("DATABASE_URL", Ui.Get("DatabaseURL")), new("CONNECTION_STRING", Ui.Get("ConnectionString")),
        new("X-API-Key", Ui.Get("APIKeyHeader")), new("SESSION_ID", Ui.Get("SessionIdentifier"))
    ];

    // The list shown in MaskManager is also the source for the detector.
    static readonly System.Text.RegularExpressions.Regex Credential = new(
        "(" + string.Join("|", Defaults.Select(p => p.Name.Replace("-", "_").Replace("_", "[_-]?"))) +
        """)["']? *[:=]""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
        System.Text.RegularExpressions.RegexOptions.CultureInvariant |
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    static string Canonical(string name) => name.Replace("-", "").Replace("_", "").ToUpperInvariant();
    static readonly Dictionary<string,string> Types = Defaults.ToDictionary(
        p => Canonical(p.Name), p => p.Name.Replace('-', '_').ToUpperInvariant());

    // Presets must explicitly opt in. Labels for manually hidden text and secrets never do.
    static readonly HashSet<string> NumberedPresets = Defaults.Where(p => p.AllowNumbering)
        .Select(p => Types[Canonical(p.Name)]).ToHashSet(StringComparer.Ordinal);
    internal static bool CanNumber(string kind) => kind is "IDENTIFIER" or "IPV4" or "IPV6" || NumberedPresets.Contains(kind) || FieldTypes.ContainsValue(kind);

    // Hide through end of line even when the value or URL is still being drawn.
    static readonly System.Text.RegularExpressions.Regex Sensitive = new(
        """gh[pousr]_|github_pat_|AKIA|(?i:--password)(?:[ =]|$)""",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking |
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static readonly System.Text.RegularExpressions.Regex Authority = new(
        """://[^/\s?#]*""", System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    static readonly System.Text.RegularExpressions.Regex MaskedHost = new(
        @"^\[MASKED:IPV[46](?:_[0-9]{1,4})?\](?::[0-9]{1,5})?$",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    static int CredentialUrl(string line)
    {
        foreach (System.Text.RegularExpressions.Match match in Authority.Matches(line))
        {
            var host = match.ValueSpan[3..];
            if (host.Contains('@')) return match.Index;
            if (!host.Contains(':') || MaskedHost.IsMatch(host)) continue;
            // A bracketed IPv6 literal can contain several colons.
            if (host.StartsWith("[") && host.IndexOf(']') is int end && end > 0 &&
                System.Net.IPAddress.TryParse(host[1..end], out _))
            {
                host = host[(end + 1)..];
                if (host.IsEmpty) continue;
                if (host[0] != ':') return match.Index;
            }
            // A numeric suffix is ambiguous until the authority is terminated.
            // A later frame could still append @host to the digits.
            if (match.Index + match.Length == line.Length) return match.Index;
            var port = host[(host.IndexOf(':') + 1)..];
            if (!ushort.TryParse(port, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _)) return match.Index;
        }
        return -1;
    }

    // Match the whole token before parsing, including malformed groups and zone names.
    static readonly Regex V6Token = new(
        @"\[[a-zA-Z0-9_.:%-]+\]|[a-zA-Z0-9_.:%-]+", RegexOptions.NonBacktracking);
    static readonly Regex V6Field = new(
        """\bIP(?:V6)?[_-]?ADDR(?:ESS)?["']?\s*[:=]\s*["']?""",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex V6MaskedValue = new(
        """^\[MASKED(?::(?:IPV6(?:_[0-9]{1,4})?|SECRET|MANUAL|PATTERN))?\](?::[0-9]{1,5})?["']?\s*[,}]?\s*$""",
        RegexOptions.NonBacktracking);
    static readonly Regex MacAddress = new(@"^(?:[a-fA-F0-9]{2}:){5}[a-fA-F0-9]{2}$",
        RegexOptions.NonBacktracking);

    internal static bool ParseIPv6(string text, out IPAddress ip, out string zone)
    {
        ip = IPAddress.IPv6None;
        zone = "";
        int percent = text.IndexOf('%');
        if (percent >= 0)
        {
            zone = text[(percent+1)..];
            if (zone.Length == 0 || zone.Contains('%')) return false;
            if (zone.All(char.IsAsciiDigit))
            {
                if (!uint.TryParse(zone, out var id)) return false;
                zone = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            text = text[..percent];
        }
        if (!IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetworkV6)
            return false;
        ip = address;
        return true;
    }

    // Detection deliberately accepts out-of-range octets. An address typo is still private.
    static readonly System.Text.RegularExpressions.Regex IPv4 = new(
        @"[0-9]+(?:\.[0-9]+){3,}", System.Text.RegularExpressions.RegexOptions.NonBacktracking);
    static readonly System.Text.RegularExpressions.Regex AddressField = new(
        """\bIP(?:V4)?[_-]?ADDR(?:ESS)?["']?\s*[:=]""",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking |
        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    static readonly System.Text.RegularExpressions.Regex AddressValue = new(
        """^\s*["']?(?<host>[0-9]+(?:\.[0-9]+){3}|\[MASKED(?::(?:IPV[46](?:_[0-9]{1,4})?|SECRET|MANUAL|PATTERN|IP_ADDRESS))?\])(?::[0-9]{1,5})?["']?\s*[,}]?\s*$""",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    // Separate allowlist: credential presets never become identifiers.
    static readonly Dictionary<string,string> FieldTypes = new()
    {
        ["USER"] = "USER", ["USERNAME"] = "USER", ["HOST"] = "HOST", ["HOSTNAME"] = "HOST",
        ["CLIENTID"] = "CLIENT_ID", ["TENANTID"] = "TENANT_ID",
        ["FINGERPRINT"] = "FINGERPRINT", ["SSHFINGERPRINT"] = "FINGERPRINT"
    };
    static readonly Regex IdentityField = new(
        """(?:^|[\s{,;"'])(?<key>USER(?:[_-]?NAME)?|HOST(?:[_-]?NAME)?|CLIENT[_-]?ID|TENANT[_-]?ID|(?:SSH[_-]?)?FINGERPRINT)["']?\s*[:=]""",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex IdentityValue = new(
        """^\s*["']?(?<id>[\p{L}0-9_.@-]+|SHA256:[A-Za-z0-9+/]{43}=?|\[MASKED(?::(?:USER|HOST|CLIENT_ID|TENANT_ID|FINGERPRINT|SECRET|MANUAL|PATTERN|FIELD|GITHUB_TOKEN|AWS_ACCESS_KEY|PASSWORD|URL_CREDENTIAL|PRIVATE_KEY)(?:_[0-9]{1,4})?)?\])["']?\s*[,}]?\s*$""",
        RegexOptions.NonBacktracking);

    // Only offsets are retained for this pass. Merged spans cannot be numbered.
    readonly record struct IdentitySpan(int End, int Start, int Length);

    // cat -n and nl separate their line numbers with spaces or a tab.
    // Tabs have been removed from the visible projection, so consult the source offsets.
    static ReadOnlySpan<char> KeyBody(string line, string input, List<int> positions, int begin)
    {
        var text = line.AsSpan().Trim();
        int offset = line.Length - line.AsSpan().TrimStart().Length;
        for (int n = 0; n < text.Length && char.IsAsciiDigit(text[n]); n++)
        {
            if (n + 1 == text.Length) break;
            int at = begin + offset + n;
            if (input.AsSpan(positions[at]+1, positions[at+1]-positions[at]-1).Contains('\t'))
                return text[(n+1)..].TrimStart();
            if (text[n+1] is ' ' or ':' or '|')
                return text[(n+2)..].TrimStart();
        }
        return text;
    }

    static bool EncodedBody(ReadOnlySpan<char> body)
    {
        foreach (char c in body)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '=')) return false;
        return !body.IsEmpty;
    }

    static void ProtectLines(string input, string plain, List<int> positions, int[] delta,
        IEnumerable<string> prefixes, bool clipped, string?[] kinds, Dictionary<int, IdentitySpan>? spansByOffset, bool maskIPv4, bool maskFields, bool maskIPv6)
    {
        var extra = prefixes.Where(x => !string.IsNullOrEmpty(x)).ToArray();
        bool privateKey = false;
        bool possibleBody = clipped;
        int blockStart = 0;
        int left = 0, index = 0;
        while (left < input.Length)
        {
            int right = input.IndexOf('\n', left);
            if (right < 0) right = input.Length;
            int begin = index;
            while (index < positions.Count && positions[index] < right) index++;
            int hide = right;
            string kind = "UNKNOWN";
            void Cover(int offset, string type)
            {
                if (offset >= hide) return;
                hide = offset;
                kind = type;
            }
            if (index > begin)
            {
                var line = plain.Substring(begin, index - begin);
                var m = Credential.Match(line);
                if (m.Success) Cover(positions[begin + m.Index + m.Length - 1] + 1,
                    Types.GetValueOrDefault(Canonical(m.Groups[1].Value), "SECRET"));
                int url = CredentialUrl(line);
                if (url >= 0) Cover(positions[begin + url], "URL_CREDENTIAL");
                var sensitive = Sensitive.Match(line);
                if (sensitive.Success) Cover(positions[begin + sensitive.Index],
                    sensitive.Value.StartsWith("--", StringComparison.Ordinal) ? "PASSWORD" :
                    sensitive.Value == "AKIA" ? "AWS_ACCESS_KEY" : "GITHUB_TOKEN");
                bool keyMarker = line.Contains("PRIVATE KEY-----", StringComparison.Ordinal);
                if (keyMarker && line.Contains("-----BEGIN ", StringComparison.Ordinal)) privateKey = true;
                // A screen can start inside a PEM block, even without the clipped flag.
                var body = KeyBody(line, input, positions, begin);
                // Only exempt a completed, isolated SHA-256-like line. Never exempt
                // inside a key, at a clipped edge or after a possible body line.
                bool checksum = !privateKey && !possibleBody && right < input.Length && body.Length == line.Length && input.AsSpan(right).Trim().IsEmpty &&
                    body.Length == 64 && body.IndexOfAnyExcept("0123456789abcdefABCDEF") < 0 &&
                    body.IndexOfAnyInRange('0','9') >= 0 && body.IndexOfAny("abcdefABCDEF") >= 0;
                bool encoded = EncodedBody(body);
                if (!checksum && encoded && (possibleBody || body.Length is 64 or 70 or 76))
                {
                    possibleBody = true;
                    Cover(left, "PRIVATE_KEY");
                }
                else possibleBody = false;
                if (privateKey) Cover(left, "PRIVATE_KEY");
                if (keyMarker && line.Contains("-----END ", StringComparison.Ordinal))
                {
                    if (!privateKey) { delta[blockStart]++; delta[right]--; kinds[blockStart] = "PRIVATE_KEY"; }
                    privateKey = false;
                    blockStart = right + 1;
                }
                foreach (string prefix in extra)
                {
                    int pos = line.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                    if (pos >= 0) Cover(positions[begin + pos + prefix.Length - 1] + 1, "PATTERN");
                }
                if (maskFields)
                {
                    var field = IdentityField.Match(line);
                    if (field.Success)
                    {
                        int start = field.Index + field.Length;
                        int boundary = positions[begin + start - 1] + 1;
                        string type = FieldTypes[Canonical(field.Groups["key"].Value)];
                        var id = IdentityValue.Match(line, start, line.Length - start).Groups["id"];
                        if (!id.Success || id.Length > 256 ||
                            (id.ValueSpan[0] != '[' && (type == "FINGERPRINT") != id.ValueSpan.StartsWith("SHA256:")))
                            Cover(boundary, "FIELD");
                        else if (id.ValueSpan[0] != '[')
                        {
                            int from = positions[begin + id.Index];
                            int to = positions[begin + id.Index + id.Length - 1] + 1;
                            if (to > hide) Cover(boundary, "FIELD");
                            else
                            {
                                delta[from]++;
                                delta[to]--;
                                kinds[from] = type;
                                spansByOffset![from] = new(to, begin + id.Index, id.Length);
                            }
                        }
                    }
                }
                bool namedV6 = false;
                if (maskIPv6 && (line.Contains(':') || line.Contains("ipv6", StringComparison.OrdinalIgnoreCase)))
                {
                    var field6 = V6Field.Match(line);
                    int namedStart = field6.Success ? field6.Index + field6.Length : -1;
                    foreach (Match token in V6Token.Matches(line))
                    {
                        int index6 = token.Index;
                        string raw = token.Value.TrimEnd('.');
                        if (index6 < namedStart && index6 + raw.Length > namedStart)
                        {
                            raw = raw[(namedStart-index6)..];
                            index6 = namedStart;
                        }
                        bool bracket = raw.StartsWith('[') && raw.EndsWith(']');
                        string host = bracket ? raw[1..^1] : raw;
                        int colons = host.Count(c => c == ':');
                        if (colons < 2) continue;
                        bool named = index6 == namedStart;
                        bool valid = ParseIPv6(host, out var ip, out var zone);
                        if (!valid && !named && !bracket &&
                            (MacAddress.IsMatch(host) || (colons < 3 && !host.Contains("::")))) continue;
                        if (named) namedV6 = true;
                        if (valid && !named && zone.Length == 0 &&
                            (ip.Equals(IPAddress.IPv6Loopback) || ip.Equals(IPAddress.IPv6Any))) continue;
                        int from = positions[begin+index6];
                        int to = positions[begin+index6+raw.Length-1]+1;
                        if (to > hide)
                        {
                            if (from < hide) Cover(from,kind);
                            continue;
                        }
                        delta[from]++;
                        delta[to]--;
                        kinds[from] = "IPV6";
                        if (valid) spansByOffset![from] = new(to,begin+index6+(bracket ? 1 : 0),host.Length);
                    }
                    if (!namedV6 && field6.Success &&
                        field6.Value.StartsWith("IPV6", StringComparison.OrdinalIgnoreCase) &&
                        !V6MaskedValue.IsMatch(line[namedStart..]))
                        Cover(positions[begin + namedStart - 1] + 1, "IPV6");
                }
                if (maskIPv4)
                {
                    var field = AddressField.Match(line);
                    int named = -1;
                    if (field.Success && !namedV6)
                    {
                        int start = field.Index + field.Length;
                        var value = AddressValue.Match(line, start, line.Length - start);
                        if (value.Success) named = value.Groups["host"].Index;
                        else Cover(positions[begin + start - 1] + 1, "IP_ADDRESS");
                    }
                    foreach (System.Text.RegularExpressions.Match ip in IPv4.Matches(line))
                    {
                        int from = positions[begin + ip.Index];
                        int to = positions[begin + ip.Index + ip.Length - 1] + 1;
                        if (to > hide)
                        {
                            if (from < hide) Cover(from, kind);
                            continue;
                        }
                        if (ip.Index != named && (ip.Value == "0.0.0.0" ||
                            (ip.Value.StartsWith("127.", StringComparison.Ordinal) &&
                             System.Net.IPAddress.TryParse(ip.Value, out var local) && System.Net.IPAddress.IsLoopback(local)))) continue;
                        delta[from]++;
                        delta[to]--;
                        kinds[from] ??= "IPV4";
                        spansByOffset!.TryAdd(from, new(to, begin + ip.Index, ip.Length));
                    }
                }
            }
            if (left == 0 && clipped) Cover(left, "CLIPPED");
            if (hide < right) { delta[hide]++; delta[right]--; kinds[hide] = kind; }
            left = right + 1;
        }
    }

    internal static IEnumerable<string> Variants(string rule)
    {
        yield return rule;
        if (rule.IndexOfAny(['\r', '\n', '\t', ' ']) < 0) yield break;
        var normalized = rule.ReplaceLineEndings("\n");
        yield return normalized;
        yield return normalized.Replace("\n", "\r\n");
        yield return normalized.Replace('\n', '\r');
        foreach (var line in normalized.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            yield return line.TrimEnd();
            foreach (var part in line.Split('\t', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                yield return part;
        }
    }

    // Keep one extra window for matches crossing the left edge of a published snapshot.
    public static string Filter(string input, IEnumerable<string> rules, IEnumerable<string>? prefixes = null, bool clipped = false, Action<int>? report = null,
        MaskLabels? labels = null, Func<string,LiteralType>? classify = null, bool maskIPv4 = false, bool maskFields = false, SessionMatcher? matcher = null, bool maskIPv6 = false)
    {
        int start = Math.Max(0, input.Length - Limit);
        if (start < input.Length && char.IsLowSurrogate(input[start])) start++;
        var types = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var type = (classify?.Invoke(rule) ?? LiteralType.SECRET).ToString();
            foreach (var variant in Variants(rule))
                if (variant.Length > 0)
                {
                    // Derived fragments of a multiline identifier are not standalone identities.
                    string tag = type == "IDENTIFIER" && variant != rule ? "SECRET" : type;
                    if (!types.TryAdd(variant, tag) && !CanNumber(tag)) types[variant] = tag;
                }
        }
        var patterns = types.Keys;
        if (input.Length == 0) return input[start..];

        // Match the literal stream and a projection ignoring common terminal escapes.
        // Difference counts merge overlaps without feeding replacements to the matcher.
        int[] delta = new int[input.Length + 1];
        var visible = new StringBuilder();
        var positions = new List<int>();
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\x1b' && i + 1 < input.Length && input[i+1] == '[')
            {
                i += 2;
                while (i < input.Length && input[i] is >= ' ' and <= '?') i++;
                if (i < input.Length && input[i] is not (>= '@' and <= '~')) i--;
                continue;
            }
            if (char.IsControl(c)) continue;
            visible.Append(c);
            positions.Add(i);
        }
        string plain = visible.ToString();
        var kinds = new string?[delta.Length];
        var spansByOffset = maskIPv4 || maskIPv6 || maskFields ? new Dictionary<int, IdentitySpan>() : null;
        ProtectLines(input, plain, positions, delta, prefixes ?? [], clipped, kinds, spansByOffset, maskIPv4, maskFields, maskIPv6);
        matcher?.Scan(input, null, delta, kinds);
        if (plain.Length != input.Length) matcher?.Scan(plain, positions, delta, kinds);
        foreach (string pattern in patterns)
        {
            Match(input, pattern, null, delta, kinds, types[pattern]);
            if (plain.Length != input.Length && !pattern.Any(char.IsControl))
                Match(plain, pattern, positions, delta, kinds, types[pattern]);
        }
        var markerText = new[] { "[MASKED]", "●", "■", "＊", "…" }
            .FirstOrDefault(m => matcher?.Scan(m) != true && !patterns.Any(p => m.Contains(p, StringComparison.Ordinal))) ?? "";
        var result = new StringBuilder();
        int depth = 0;
        int spans = 0;
        string? spanKind = null;
        int first = -1;
        for (int i = 0; i <= input.Length; i++)
        {
            depth += delta[i];
            if (depth > 0)
            {
                if (first < 0) { first = i; spanKind = kinds[i]; }
                // Adjacent/overlapping matches form one redaction. A sensitive context wins.
                else if (kinds[i] is { } next && spanKind != null && CanNumber(spanKind) && !CanNumber(next))
                    spanKind = next;
                continue;
            }
            if (first >= 0 && i > start)
            {
                spans++;
                string marker = markerText;
                if (labels != null && labels.Mode != MaskLabelMode.Plain)
                {
                    string valueToHide = input[first..i];
                    string kind = spanKind ?? "SECRET";
                    bool fragment = kind == "IDENTIFIER" && types.GetValueOrDefault(valueToHide) != "IDENTIFIER" && matcher?.ExactIdentifier(valueToHide) != true;
                    if (kind is "IPV4" or "IPV6" || FieldTypes.ContainsValue(kind))
                    {
                        // Never assign identity to a merged region containing extra text.
                        if (spansByOffset != null && spansByOffset.TryGetValue(first, out var span) && span.End == i)
                            valueToHide = plain.Substring(span.Start, span.Length);
                        else fragment = true;
                    }
                    var candidate = fragment ? $"[MASKED:{kind}]" : labels.Marker(kind, valueToHide);
                    if (matcher?.Scan(candidate) != true && !patterns.Any(p => candidate.Contains(p, StringComparison.Ordinal))) marker = candidate;
                }
                result.Append(marker);
            }
            first = -1;
            if (i >= start && i < input.Length) result.Append(input[i]);
        }
        if (spans > 0) report?.Invoke(spans);
        string value = result.ToString();
        if (value.Length > Limit)
        {
            int offset = value.Length - Limit;
            if (char.IsLowSurrogate(value[offset])) offset++;
            value = value[offset..];
        }
        // A replacement can itself contain a short registered value.
        if ((spans > 0 && matcher?.Scan(value) == true) || patterns.Any(p => value.Contains(p, StringComparison.Ordinal)))
        {
            foreach (var marker in new[] { "●", "■", "＊", "…" })
                if (matcher?.Scan(marker) != true && !patterns.Contains(marker)) return marker;
            return "";
        }
        return value;
    }

    static void Match(string text, string pattern, List<int>? positions, int[] delta, string?[] kinds, string kind)
    {
        int[] fallback = new int[pattern.Length];
        int k = 0;
        for (int i = 1; i < pattern.Length; i++)
        {
            while (k > 0 && pattern[i] != pattern[k]) k = fallback[k-1];
            if (pattern[i] == pattern[k]) k++;
            fallback[i] = k;
        }
        k = 0;
        for (int i = 0; i < text.Length; i++)
        {
            while (k > 0 && text[i] != pattern[k]) k = fallback[k-1];
            if (text[i] == pattern[k]) k++;
            if (k != pattern.Length) continue;
            int first = i + 1 - k;
            int offset = positions?[first] ?? first;
            if (kinds[offset] == null || (CanNumber(kinds[offset]!) && !CanNumber(kind))) kinds[offset] = kind;
            delta[positions?[first] ?? first]++;
            delta[(positions?[i] ?? i) + 1]--;
            k = fallback[k-1];
        }
        // Never publish a suffix that may become a secret on the next read.
        if (k > 0)
        {
            int first = text.Length - k;
            int offset = positions?[first] ?? first;
            if (kinds[offset] == null || (CanNumber(kinds[offset]!) && !CanNumber(kind))) kinds[offset] = kind;
            delta[positions?[first] ?? first]++;
            delta[^1]--;
        }
    }
}
