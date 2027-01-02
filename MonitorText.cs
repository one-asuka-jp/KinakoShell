using System.Globalization;
using System.Text;

namespace KinakoShell;

internal static class MonitorText
{
    // Keep only the edited text across draft boundaries, never the pre-mask original.
    public static string Draft(string history, string output)
    {
        var text = history + output;
        int start = Math.Max(0, text.Length - 24000);
        if (start > 0 && char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }

    // Filter before cropping so a token crossing the left edge is still recognized.
    public static (string Text, string? Original, int Count) Review(string history, string raw, bool clipped,
        Func<string, bool, Action<int>, string> filter)
    {
        int count = 0;
        var safe = filter(history + raw, clipped, n => count = n);
        var original = Draft(history, raw);
        return safe == original ? (safe, null, 0) : (safe, original, count);
    }

    // Presentation only. Never execute terminal commands or pass the annotated view to the editor.
    public static string Render(string text, bool marks)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (marks) result.Append('␍');
                if (i + 1 == text.Length || text[i+1] != '\n') result.AppendLine();
            }
            else if (c == '\n')
            {
                if (marks) result.Append('␊');
                result.AppendLine();
            }
            else if (c == '\t') result.Append(marks ? "⇥" : "\t");
            else if (!marks && c is '\u001b' or '\u009b' or '\u009d' or '\u0090' or '\u009e' or '\u009f')
                i = EscapeEnd(text, i);
            else if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                if (marks) result.Append(c < 32 ? ((char)(0x2400 + c)).ToString() : $"\\u{(int)c:X4}");
            }
            else result.Append(c);
        }
        return result.ToString();
    }

    static int EscapeEnd(string s, int i)
    {
        var kind = s[i];
        if (kind == '\u001b')
        {
            if (++i >= s.Length) return i;
            kind = s[i];
            if (kind is '\r' or '\n') return i - 1;
        }
        if (kind is '[' or '\u009b')
        {
            while (i+1 < s.Length && s[i+1] is >= ' ' and <= '?') i++;
            if (i+1 < s.Length && s[i+1] is >= '@' and <= '~') i++;
        }
        else if (kind is ']' or 'P' or '^' or '_' or 'X' or '\u009d' or '\u0090' or '\u009e' or '\u009f')
        {
            while (++i < s.Length)
            {
                if (s[i] is '\a' or '\u009c') break;
                if (s[i] == '\u001b' && i+1 < s.Length && s[i+1] == '\\') return i+1;
            }
        }
        else if (kind is >= ' ' and <= '/')
        {
            while (i+1 < s.Length && s[i+1] is >= ' ' and <= '/') i++;
            if (i+1 < s.Length && s[i+1] is >= '0' and <= '~') i++;
        }
        return i;
    }
}

// Cache only the filtered result. A failed recomputation invalidates the old entry.
internal sealed class FrameMaskCache
{
    (long Frame, long Rules, int Version, bool Review, bool Clipped)? key;
    (string Text, int Count) result;

    public (string Text, int Count) Get(long frame, long rules, int version, bool review,
        bool clipped, Func<Action<int>, string> compute)
    {
        var next = (frame, rules, version, review, clipped);
        if (key == next) return result;
        key = null;
        result = ("", 0);
        int count = 0;
        var text = compute(n => count = n);
        result = (text, count);
        key = next;
        return result;
    }
}
