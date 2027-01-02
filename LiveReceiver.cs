using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace KinakoShell;

internal sealed partial class LiveReceiver : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly object gate = new();
    private readonly Timer sweep;
    private string? sessionId;
    private string text = "";
    private DateTimeOffset deadline, lease;
    private DateTimeOffset? reviewUntil;
    readonly Dictionary<CancellationTokenSource,string> connections = new();

    void CancelStreams(string? owner = null)
    {
        foreach (var pair in connections.ToArray())
            if (owner == null || pair.Value == owner) pair.Key.Cancel();
    }

    private long revision, generation, reads;
    private int streams;
    private bool blocked;
    private DateTimeOffset? lastRead;
    internal record Viewer(string Login, string Address, DateTimeOffset Last, long Tail, long Events, int Active, bool Test = false,
        string Code = "", string Label = "", string Fingerprint = "", string State = "", string Name = "", [property: System.Text.Json.Serialization.JsonIgnore] long Seen = -1, DateTimeOffset? RequestedAt = null, DateTimeOffset? ApprovedAt = null)
    {
        // Set only by the publisher after authenticating an E2EE tunnel.
        [System.Text.Json.Serialization.JsonIgnore]
        public bool ViaE2EE { get; init; }
    }

    internal enum ChatMode { Waiting, Encrypted, Plain, Mixed }
    internal readonly record struct Audience(int Encrypted, int Plain)
    {
        public ChatMode Mode => (Encrypted,Plain) switch {
            (0,0) => ChatMode.Waiting, (_,0) => ChatMode.Encrypted,
            (0,_) => ChatMode.Plain, _ => ChatMode.Mixed
        };
        public static Audience Count(Viewer[]? entries)
        {
            int encrypted = 0, plain = 0;
            foreach (var v in entries ?? [])
            {
                if (v.State != "approved" || v.Code == "HOST") continue;
                if (v.ViaE2EE) encrypted++; else plain++;
            }
            return new(encrypted,plain);
        }
    }
    private long viewerNumber;
    internal record Activity(int Streams, long Reads, DateTimeOffset? LastRead, int Seconds, Viewer[]? Viewers, int Failures, ChatLine[]? Chat = null, bool ReviewClosed = false);
    readonly List<Viewer> viewers = new();

    // Serve metadata is informational only. Loopback callers can supply their own headers.
    static (string Login, string Address, string Label) Source(HttpContext context)
    {
        var headers = context.Request.Headers;
        var login = headers["Tailscale-User-Login"].ToString();
        if (login.Length > 160 || login.Any(c => !char.IsAsciiLetterOrDigit(c) && !".@_+-".Contains(c)))
            login = "";
        var forwarded = headers["X-Forwarded-For"].ToString().Split(',')[^1].Trim();
        var address = System.Net.IPAddress.TryParse(forwarded, out var ip)
            ? ip.ToString() : "";
        var label = headers["X-Kinako-Viewer"].ToString();
        if (label.Length > 32 || label.Any(c => !char.IsAsciiLetterOrDigit(c) && !"-_.".Contains(c)))
            label = "";
        return (login, address, label);
    }

    void Record(string hash, long? delivered = null, bool sse = false, int active = 0)
    {
        int i = viewers.FindIndex(v => v.Fingerprint == hash);
        var v = viewers[i];
        var now = DateTimeOffset.UtcNow;
        // A delayed SSE flush may arrive after /tail has counted a newer revision.
        if (delivered is long version)
        {
            lastRead = now;
            v = v with { Last = now };
            if (version > v.Seen)
            {
                reads++;
                v = v with { Seen = version, Tail = v.Tail + (sse ? 0 : 1), Events = v.Events + (sse ? 1 : 0) };
            }
        }
        viewers[i] = v with { Active = v.Active + active };
    }

    internal record ChatLine(long Id, DateTimeOffset Time, string Code, string Name, string Fingerprint, string Message)
    {
        // Only the local, authenticated tunnel can mark a received line as encrypted.
        [System.Text.Json.Serialization.JsonIgnore]
        public bool ViaE2EE { get; init; }
    }
    readonly Queue<ChatLine> chat = new();
    readonly Dictionary<string, DateTimeOffset> lastPost = new();
    long chatId;

    static async Task<string> ReadMessage(HttpRequest request)
    {
        using var reader = new System.IO.StreamReader(request.Body, Encoding.UTF8, false);
        return await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
    }

    public int PostChat(string session, string message, Viewer? sender = null, bool viaE2EE = false)
    {
        lock (gate)
        {
            Expire();
            if (sessionId == null || sessionId != session) return 423;
            if (message.Length > 500 || string.IsNullOrWhiteSpace(message) ||
                message.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' ||
                    char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return 400;
            var now = DateTimeOffset.UtcNow;
            var hash = sender?.Fingerprint ?? "";
            if (lastPost.TryGetValue(hash, out var last) && (now - last).TotalSeconds < 1) return 429;
            lastPost[hash] = now;
            chat.Enqueue(new(++chatId, now, sender?.Code ?? "HOST", sender?.Name ?? publisherName, hash, message.Trim()) { ViaE2EE = sender != null && viaE2EE });
            if (chat.Count > 50) chat.Dequeue();
            return 204;
        }
    }

    void ClearSession()
    {
        CancelStreams();
        sessionId = null;
        reviewUntil = null;
        text = "";
        viewers.Clear();
        registry.Clear();
        chat.Clear();
        chatId = 0;
        lastPost.Clear();
        challenges.Clear();
        newKeys.Clear();
        issued.Clear();
        rejected.Clear();
        epochs.Clear();
        failures = 0;
        streams = 0;
        generation++;
    }

    public Activity Stats()
    {
        lock (gate) return new(streams, reads, lastRead,
            Math.Max(0, (int)Math.Ceiling((deadline - DateTimeOffset.UtcNow).TotalSeconds)), viewers.ToArray(), failures, chat.ToArray(), reviewUntil != null && blocked);
    }
    private const int ReadPort = 18741, WritePort = 18742;

    public LiveReceiver(string? writeKey = null)
    {

        var builder = WebApplication.CreateSlimBuilder(Array.Empty<string>());
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(System.Net.IPAddress.Loopback, ReadPort);
            if (writeKey != null) k.Listen(System.Net.IPAddress.Loopback, WritePort);
            k.Limits.MaxRequestBodySize = 131072;
        });
        app = builder.Build();
        var encryptedRelay = new E2Relay();
        if (writeKey != null) app.UseWebSockets();
        app.Run(async context =>
        {
            var req = context.Request;
            context.Response.Headers.CacheControl = "no-store";
            var auth = req.Headers.Authorization.ToString();
            if (writeKey != null && req.Path == "/e2ee")
            {
                bool publisher = context.Connection.LocalPort == WritePort;
                if (publisher && !Matches(auth,writeKey)) { context.Response.StatusCode = 401; return; }
                await encryptedRelay.Handle(context,publisher);
                return;
            }
            IResult result = Results.NotFound();
            if (context.Connection.LocalPort == ReadPort)
            {
                if (req.Method == "GET" && req.Path == "/challenge") result = Challenge(context);
                else if (req.Path == "/chat" && req.Method is "GET" or "POST")
                {
                    var body = req.Method == "POST" ? await ReadMessage(req) : null;
                    lock (gate)
                    {
                        var status = Authorize(context, out var hash, body, chatOnly: true);
                        result = status != 200 ? Results.StatusCode(status)
                            : body == null ? Results.Json(chat.ToArray())
                            : Results.StatusCode(PostChat(sessionId!, body, viewers.Single(v => v.Fingerprint == hash)));
                    }
                }
                else if (req.Method == "GET" && req.Path == "/tail")
                    result = Read(context);
                else if (req.Method == "GET" && req.Path == "/events")
                {
                    await Events(context);
                    return;
                }
            }
            else if (writeKey != null && Matches(auth, writeKey))
            {
                var id = req.Headers["X-Session"].ToString();
                if (id.Length != 64 || !id.All(Uri.IsHexDigit)) result = Results.BadRequest();
                else if (req.Method == "GET" && req.Path == "/v6/legacy")
                {
                    context.Response.Headers.CacheControl = "no-store";
                    result = Results.Json(LegacyKeys());
                }
                else if (req.Method == "POST" && req.Path == "/v6/start")
                {
                    if (!int.TryParse(req.Query["minutes"].ToString(), out var duration) || !ValidMinutes(duration))
                        result = Results.BadRequest();
                    else
                    {
                        var keys = await req.ReadFromJsonAsync<Dictionary<string,Registration>>();
                        result = keys == null || !ValidKeys(keys) ? Results.BadRequest() :
                            Start(id, duration, keys, DecodePublisher(req.Headers["X-Kinako-Publisher"].ToString())) ? Results.Json(Stats()) : Results.Conflict();
                    }
                }
                else if (req.Method == "GET" && req.Path == "/v5/blacklist")
                    result = Blacklist(id) is { } list ? Results.Json(list) : Results.Conflict();
                else if (req.Method == "POST" && (req.Path == "/v5/extend" || req.Path == "/v5/remaining"))
                {
                    bool replace = req.Path == "/v5/remaining";
                    if (!int.TryParse(req.Query["minutes"].ToString(), out var minutes) || !ValidMinutes(minutes, replace))
                        result = Results.BadRequest();
                    else
                    {
                        bool ok = ChangeTime(id, minutes, replace);
                        result = ok ? Results.Json(Stats()) : Results.Conflict();
                    }
                }
                else if (req.Method == "PUT" && req.Path == "/v5/review")
                {
                    var value = await new System.IO.StreamReader(req.Body, Encoding.UTF8, false).ReadToEndAsync(context.RequestAborted);
                    result = Update(id, value, review: true) ? Results.Json(Stats()) : Results.Conflict();
                }
                else if (req.Path == "/v4/session")
                {
                    bool ok = req.Method switch
                    {
                        "PUT" => Update(id, await new System.IO.StreamReader(req.Body, Encoding.UTF8, false).ReadToEndAsync(context.RequestAborted)),
                        "PATCH" => Update(id, "", true),
                        "DELETE" => Stop(id),
                        _ => false
                    };
                    result = ok ? Results.Json(Stats()) : Results.Conflict();
                }
                else if (req.Path == "/v4/chat" && req.Method == "POST")
                    result = Results.StatusCode(PostChat(id, await ReadMessage(req)));
                else if (req.Path == "/v4/manage" && req.Method == "POST")
                {
                    var decision = await req.ReadFromJsonAsync<Decision>();
                    result = decision != null && Manage(id, decision) ? Results.NoContent() : Results.Conflict();
                }
            }
            await result.ExecuteAsync(context);
        });
        sweep = new Timer(_ => { lock (gate) Expire(); }, null, 1000, 1000);
    }

    static bool Matches(string auth, string key) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth), Encoding.UTF8.GetBytes("Bearer " + key));

    void Expire()
    {
        var now = DateTimeOffset.UtcNow;
        if (sessionId != null && (now >= deadline || now >= lease)) ClearSession();
        if (sessionId != null) PruneViewers(now);
        if (!blocked && reviewUntil is { } until && now >= until)
        {
            BlockScreen();
            text = "";
            revision++;
        }
    }

    void BlockScreen()
    {
        CancelStreams();
        blocked = true;
        generation++;
        streams = 0;
        for (int i = 0; i < viewers.Count; i++) viewers[i] = viewers[i] with { Active = 0 };
    }

    public static bool ValidMinutes(int minutes, bool replace = false) => minutes >= (replace ? 1 : 6) && minutes <= 1440;

    public bool ChangeTime(string id, int minutes, bool replace)
    {
        lock (gate)
        {
            Expire();
            if (sessionId != id || !ValidMinutes(minutes, replace)) return false;
            deadline = (replace ? DateTimeOffset.UtcNow : deadline).AddMinutes(minutes);
            return true;
        }
    }

    string publisherName = "配信者";
    internal static bool ValidPublisherName(string name) => name.Length <= 40 &&
        name.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c));

    static string DecodePublisher(string value)
    {
        if (value.Length == 0) return "配信者";
        if (value.Length > 160) return "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)).Trim(); }
        catch (FormatException) { return ""; }
    }

    public bool Start(string id, int minutes, Dictionary<string,Registration> keys, string name = "配信者")
    {
        lock (gate)
        {
            Expire();
            if (sessionId != null || !ValidMinutes(minutes)) return false;
            if (!ValidKeys(keys) || string.IsNullOrWhiteSpace(name) || !ValidPublisherName(name)) return false;
            publisherName = name;
            registry = new(keys);
            sessionId = id;
            generation++;
            blocked = true;
            streams = 0;
            viewerNumber = reads = revision = 0;
            lastRead = null;
            deadline = DateTimeOffset.UtcNow.AddMinutes(minutes);
            lease = DateTimeOffset.UtcNow.AddSeconds(10);
            return true;
        }
    }

    public bool Update(string id, string value, bool hold = false, bool review = false)
    {
        lock (gate)
        {
            Expire();
            if (sessionId != id || value.Length > 24000) return false;
            // Repeated review PUTs renew the session lease only. A normal update
            // (including the private PATCH) must separate consecutive publications.
            if (review && reviewUntil != null)
            {
                lease = DateTimeOffset.UtcNow.AddSeconds(10);
                return true;
            }
            reviewUntil = review ? DateTimeOffset.UtcNow.AddSeconds(30) : null;
            if (blocked != hold) revision++;
            if (hold && !blocked) BlockScreen();
            blocked = hold;
            if (hold) value = "";
            if (text != value) { text = value; revision++; }
            lease = DateTimeOffset.UtcNow.AddSeconds(10);
            return true;
        }
    }

    public bool Stop(string id)
    {
        lock (gate)
        {
            if (sessionId == null) return true; // Deadline can precede the publisher’s DELETE.
            if (id != sessionId) return false;
            ClearSession();
            return true;
        }
    }

    IResult Read(HttpContext context)
    {
        lock (gate)
        {
            Expire();
            var status = Authorize(context, out var hash);
            if (status != 200) return Results.StatusCode(status);
            Record(hash, revision);
            return Results.Json(new { revision, expiresAt = deadline, text });
        }
    }

    async Task Events(HttpContext context)
    {
        var response = context.Response;
        string source;
        using var stream = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        int keyEpoch;
        long epoch;
        lock (gate)
        {
            Expire();
            var status = Authorize(context, out source);
            if (status != 200) { response.StatusCode = status; return; }
            keyEpoch = epochs[source];
            if (streams >= 16 || viewers.Single(v => v.Fingerprint == source).Active >= 2) { response.StatusCode = 429; return; }
            epoch = generation;
            connections.Add(stream, source);
            Record(source, active: 1);
            streams++;
        }
        try
        {
            response.ContentType = "text/event-stream";
            response.Headers["X-Accel-Buffering"] = "no";
            long sent = -1;
            DateTimeOffset sentDeadline = default;
            int idle = 0;
            while (true)
            {
                string? frame = null;
                long next;
                lock (gate)
                {
                    Expire();
                    if (generation != epoch || epochs[source] != keyEpoch || sessionId == null || blocked) return;
                    next = revision;
                    if (next != sent || deadline != sentDeadline)
                    {
                        sentDeadline = deadline;
                        frame = "data: " + System.Text.Json.JsonSerializer.Serialize(new { revision, expiresAt = deadline, text }) + "\n\n";
                    }
                    else if (++idle >= 20) frame = ": keepalive\n\n";
                }
                if (frame != null)
                {
                    await response.WriteAsync(frame, stream.Token);
                    await response.Body.FlushAsync(stream.Token);
                    idle = 0;
                    lock (gate)
                    {
                        if (generation != epoch || epochs[source] != keyEpoch || sessionId == null) return;
                        Record(source, next, sse: true);
                        sent = next;
                    }
                }
                await Task.Delay(250, stream.Token);
            }
        }
        catch (OperationCanceledException) when (stream.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                connections.Remove(stream);
                if (epoch == generation && epochs[source] == keyEpoch)
                {
                    streams--;
                    Record(source, active: -1);
                }
            }
        }
    }

    public static bool PortBusy(Exception? error)
    {
        for (; error != null; error = error.InnerException)
            if (error is Microsoft.AspNetCore.Connections.AddressInUseException ||
                error is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
                return true;
        return false;
    }

    public static async Task<LiveReceiver> OpenLocalAsync(CancellationToken ct)
    {
        // A failed Kestrel host cannot be restarted. Dispose it before each retry.
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var receiver = new LiveReceiver();
            try
            {
                await receiver.app.StartAsync(ct);
                return receiver;
            }
            catch (Exception ex)
            {
                await receiver.DisposeAsync();
                if (!PortBusy(ex) || attempt >= 8) throw;
                await Task.Delay(250, ct);
            }
        }
    }
    public Task RunAsync()
    {
        app.Lifetime.ApplicationStarted.Register(() =>
            Console.WriteLine($"KinakoShell Receiver {typeof(LiveReceiver).Assembly.GetName().Version?.ToString(3)} Beta ready | Viewer 127.0.0.1:{ReadPort} | Publisher 127.0.0.1:{WritePort} | Ctrl+C to stop"));
        return app.RunAsync();
    }
    public async ValueTask DisposeAsync()
    {
        sweep.Dispose();
        lock (gate) ClearSession();
        try { await app.StopAsync(TimeSpan.FromSeconds(2)); }
        finally { await app.DisposeAsync(); }
    }
}
