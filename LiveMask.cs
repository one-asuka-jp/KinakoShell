using System.Text;

namespace KinakoShell;

internal static class LiveMask
{
    public const int Limit = 24000;
    internal sealed record Preset(string Name, string Note);
    internal static readonly Preset[] Defaults =
    [
        new("Authorization", "HTTP 認証ヘッダー"), new("Proxy-Authorization", "プロキシ認証"),
        new("Cookie", "リクエストの Cookie"), new("Set-Cookie", "応答の Cookie"),
        new("API_KEY", "API キー"), new("API_TOKEN", "API トークン"),
        new("ACCESS_TOKEN", "アクセストークン"), new("REFRESH_TOKEN", "更新トークン"),
        new("ID_TOKEN", "ID トークン"), new("TOKEN", "一般トークン"),
        new("PASSWORD", "パスワード"), new("PASSWD", "パスワードの別名"),
        new("PASSPHRASE", "パスフレーズ"), new("SECRET", "秘密値"),
        new("CLIENT_SECRET", "OAuth クライアントシークレット"),
        new("SECRET_KEY", "署名・暗号化用の鍵"), new("PRIVATE_KEY", "秘密鍵の代入行"),
        new("AWS_SECRET_ACCESS_KEY", "AWS シークレットアクセスキー"),
        new("AWS_SESSION_TOKEN", "AWS セッショントークン"),
        new("DATABASE_URL", "データベースの接続 URL"), new("CONNECTION_STRING", "接続文字列"),
        new("X-API-Key", "API キーのヘッダー"), new("SESSION_ID", "セッション識別子")
    ];

    // The list shown in MaskManager is also the source for the detector.
    static readonly System.Text.RegularExpressions.Regex Credential = new(
        "(?:" + string.Join("|", Defaults.Select(p => p.Name.Replace("-", "_").Replace("_", "[_-]?"))) +
        """)["']? *[:=]""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
        System.Text.RegularExpressions.RegexOptions.CultureInvariant |
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    // Hide through end of line even when the value or URL is still being drawn.
    static readonly System.Text.RegularExpressions.Regex Sensitive = new(
        """gh[pousr]_|github_pat_|AKIA|(?i:--password)(?:[ =]|$)""",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking |
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static readonly System.Text.RegularExpressions.Regex Authority = new(
        """://[^/\s?#]*""", System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    static int CredentialUrl(string line)
    {
        foreach (System.Text.RegularExpressions.Match match in Authority.Matches(line))
        {
            var host = match.ValueSpan[3..];
            if (host.Contains('@')) return match.Index;
            if (!host.Contains(':')) continue;
            // A bracketed IPv6 literal can contain several colons.
            if (host.StartsWith("[") && host.IndexOf(']') is int end && end > 0 &&
                System.Net.IPAddress.TryParse(host[1..end], out _))
            {
                host = host[(end + 1)..];
                if (host.IsEmpty) continue;
                if (host[0] != ':') return match.Index;
            }
            var port = host[(host.IndexOf(':') + 1)..];
            if (!ushort.TryParse(port, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _)) return match.Index;
        }
        return -1;
    }

    static void ProtectLines(string input, string plain, List<int> positions, int[] delta,
        IEnumerable<string> prefixes, bool clipped)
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
            if (index > begin)
            {
                var line = plain.Substring(begin, index - begin);
                var m = Credential.Match(line);
                if (m.Success) hide = positions[begin + m.Index + m.Length - 1] + 1;
                int url = CredentialUrl(line);
                if (url >= 0) hide = Math.Min(hide, positions[begin + url]);
                var sensitive = Sensitive.Match(line);
                if (sensitive.Success) hide = Math.Min(hide, positions[begin + sensitive.Index]);
                bool keyMarker = line.Contains("PRIVATE KEY-----", StringComparison.Ordinal);
                if (keyMarker && line.Contains("-----BEGIN ", StringComparison.Ordinal)) privateKey = true;
                // A screen can start inside a PEM block, even without the clipped flag.
                bool encoded = line.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=');
                if (encoded && (possibleBody || line.Trim().Length is 64 or 70 or 76))
                {
                    possibleBody = true;
                    hide = left;
                }
                else possibleBody = false;
                if (privateKey) hide = left;
                if (keyMarker && line.Contains("-----END ", StringComparison.Ordinal))
                {
                    if (!privateKey) { delta[blockStart]++; delta[right]--; }
                    privateKey = false;
                    blockStart = right + 1;
                }
                foreach (string prefix in extra)
                {
                    int pos = line.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                    if (pos >= 0) hide = Math.Min(hide, positions[begin + pos + prefix.Length - 1] + 1);
                }
            }
            if (left == 0 && clipped) hide = left;
            if (hide < right) { delta[hide]++; delta[right]--; }
            left = right + 1;
        }
    }

    static IEnumerable<string> Variants(string rule)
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
    public static string Filter(string input, IEnumerable<string> rules, IEnumerable<string>? prefixes = null, bool clipped = false, Action<int>? report = null)
    {
        int start = Math.Max(0, input.Length - Limit);
        if (start < input.Length && char.IsLowSurrogate(input[start])) start++;
        var patterns = rules.SelectMany(Variants).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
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
        ProtectLines(input, plain, positions, delta, prefixes ?? [], clipped);
        foreach (string pattern in patterns)
        {
            Match(input, pattern, null, delta);
            if (plain.Length != input.Length && !pattern.Any(char.IsControl))
                Match(plain, pattern, positions, delta);
        }
        var markerText = new[] { "[MASKED]", "●", "■", "＊", "…" }
            .FirstOrDefault(m => !patterns.Any(p => m.Contains(p, StringComparison.Ordinal))) ?? "";
        var result = new StringBuilder();
        int depth = 0;
        int spans = 0;
        bool hidden = false;
        for (int i = 0; i < input.Length; i++)
        {
            depth += delta[i];
            if (i < start) continue;
            if (depth == 0) result.Append(input[i]);
            else if (!hidden) { spans++; result.Append(markerText); }
            hidden = depth > 0;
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
        if (patterns.Any(p => value.Contains(p, StringComparison.Ordinal)))
        {
            foreach (var marker in new[] { "●", "■", "＊", "…" })
                if (!patterns.Contains(marker)) return marker;
            return "";
        }
        return value;
    }

    static void Match(string text, string pattern, List<int>? positions, int[] delta)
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
            delta[positions?[first] ?? first]++;
            delta[(positions?[i] ?? i) + 1]--;
            k = fallback[k-1];
        }
        // Never publish a suffix that may become a secret on the next read.
        if (k > 0)
        {
            int first = text.Length - k;
            delta[positions?[first] ?? first]++;
            delta[^1]--;
        }
    }
}
