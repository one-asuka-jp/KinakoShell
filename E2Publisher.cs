using System.IO;

namespace KinakoShell;

// Only used on the publisher, with a non-listening instance of the session state.
internal sealed partial class LiveReceiver
{
    long sentChat;
    public void AttachPeer(string id, string hash)
    {
        lock (gate)
        {
            if (sessionId != id || viewers.Count != 0) throw new InvalidOperationException();
            registry.TryGetValue(hash,out var entry);
            if (entry?.Policy is "banned" or "revoked") throw new UnauthorizedAccessException();
            var now = DateTimeOffset.UtcNow;
            viewers.Add(new Viewer("E2EE","—",now,0,0,0,false,"V001","E2EE",hash,
                string.IsNullOrEmpty(entry?.Name) ? "unknown" : "pending",entry?.Name ?? "",RequestedAt:now));
            epochs[hash] = 0;
        }
    }

    public async Task<Activity> Exchange(Tunnel link,string id,string hash,string? value,bool review,CancellationToken ct)
    {
        Publication frame;
        long version;
        int epoch;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            // LivePanels passes only its approved snapshot in review mode.
            // Use the same persistent update as the built-in and remote v4 paths.
            // The legacy v5 route expires its snapshots after 30 seconds.
            if (!Update(id,value ?? "",value == null)) throw new InvalidDataException("Session expired");
            var v = viewers.SingleOrDefault(x => x.Fingerprint == hash);
            if (v == null || v.State is "banned" or "revoked" or "rejected") throw new UnauthorizedAccessException();
            var allowed = v.State == "approved";
            var lines = allowed ? chat.Where(c => c.Id > sentChat && c.Code == "HOST").Select(c => c.Message).ToArray() : [];
            sentChat = chatId;
            frame = new(allowed,allowed && !blocked ? text : null,lines,review);
            version = revision;
            epoch = epochs[hash];
        }
        var reply = await link.Publish(frame,ct);
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            Expire();
            if (sessionId != id) throw new InvalidDataException("Session expired");
            var v = viewers.SingleOrDefault(x => x.Fingerprint == hash);
            if (v != null && v.State == "approved" && frame.Approved && epochs[hash] == epoch)
            {
                if (frame.Screen != null) Record(hash,version);
                if (reply.Message != null && PostChat(id,reply.Message,v) != 204)
                    throw new InvalidDataException("Invalid E2EE chat");
            }
            return Stats();
        }
    }
}
