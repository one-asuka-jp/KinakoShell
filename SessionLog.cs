using System.IO;
using System.Text;
using System.Text.Json;

namespace KinakoShell;

internal sealed class SessionLog : IDisposable
{
    readonly StreamWriter? writer;
    public bool HasEvents => writer != null;
    readonly bool includeScreen;
    readonly Func<string,string> filter;
    readonly Dictionary<string,string> states = new();
    readonly JsonSerializerOptions options = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    long lastChat;
    bool? published;
    string? previous;
    long previousRevision;

    public SessionLog(string? path, bool screen, Func<string,string> mask)
    {
        includeScreen = screen;
        filter = mask;
        if (path != null) writer = Open(path);
    }

    public void Write(string kind, object? data = null) =>
        writer?.WriteLine(JsonSerializer.Serialize(new { time = DateTimeOffset.Now, kind, data }, options));

    public void Audit(string action, int count) =>
        Write("マスク", new { action, count });

    public void Observe(LiveReceiver.Activity activity, string? output, bool final = false, long maskRevision = 0)
    {
        if (!final && published != (output != null))
        {
            published = output != null;
            Write(output == null ? "閲覧禁止" : "公開");
        }
        foreach (var viewer in (HasEvents ? activity.Viewers : null) ?? [])
        {
            if (states.TryGetValue(viewer.Code, out var state) && state == viewer.State) continue;
            states[viewer.Code] = viewer.State;
            Write("閲覧者", new { viewer.Code, viewer.State, viewer.Test });
        }
        foreach (var line in (HasEvents ? activity.Chat : null) ?? [])
        {
            if (line.Id <= lastChat) continue;
            if (line.Id > lastChat + 1) Write("チャット未取得", line.Id - lastChat - 1);
            var message = filter(line.Message);
            if (message != line.Message) Audit("チャット記録の自動マスク", 1);
            Write("チャット", new { line.Time, line.Code, message });
            lastChat = line.Id;
        }
        if (!includeScreen && masked == null) return;
        if (output == previous && previousRevision == maskRevision) return;
        var safe = output == null ? null : filter(output);
        if (safe != null && safe != previous)
        {
            if (safe != output) Audit("公開画面の保存時に追加マスク", 1);
            if (includeScreen) Write("公開画面", safe);
            masked?.WriteLine(safe);
        }
        previous = safe;
        previousRevision = maskRevision;
    }

    StreamWriter? console, masked;
    bool disposed;

    public static SessionLog Start(string root, DateTime start, bool screen, bool redact, Func<string,string> mask, bool events, bool raw)
    {
        if (!events && (!redact || raw || screen)) throw new ArgumentException(Ui.Get("InvalidLogSettings"));
        var stamp = start.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        Directory.CreateDirectory(root);
        for (int i = 0; i < 1000; i++)
        {
            var directory = Path.Combine(root, i == 0 ? stamp : $"{stamp}_{i:D2}");
            if (Directory.Exists(directory) || File.Exists(directory)) continue;
            // Reserve the entire directory, including when the two sessions use different files.
            var staging = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
            try { Directory.Move(staging.FullName, directory); }
            catch (IOException) when (Directory.Exists(directory)) { continue; }
            finally { if (Directory.Exists(staging.FullName)) Directory.Delete(staging.FullName); }
            var log = new SessionLog(events ? Path.Combine(directory, "session.jsonl") : null, screen, mask);
            try
            {
                if (raw) log.console = Open(Path.Combine(directory, "console.txt"));
                if (redact) log.masked = Open(Path.Combine(directory, "console-masked.txt"));
                return log;
            }
            catch { log.Dispose(); throw; }
        }
        throw new IOException(Ui.Get("TooManyLogFoldersWithThe"));
    }

    static StreamWriter Open(string path) => new(new FileStream(path, FileMode.CreateNew,
        FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };

    public void ConsoleOutput(string data)
    {
        if (console == null) return;
        console.Write(data);
        Write("端末出力", data);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        using (writer)
        using (console)
            masked?.Dispose();
    }
}
