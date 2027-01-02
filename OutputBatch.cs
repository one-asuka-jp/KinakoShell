using System.Text;

namespace KinakoShell;

// The pipe reader must never wait on the UI while ConPTY is being closed.
// Schedule one UI callback per batch, in the same order as the pipe reads.
internal sealed class OutputBatch(Action<Action> schedule, Action<string> consume)
{
    const int Limit = 64 * 1024;
    readonly object gate = new();
    StringBuilder? pending;

    public void Append(string text)
    {
        if (text.Length == 0) return;
        StringBuilder batch;
        lock (gate)
        {
            if (pending != null && pending.Length + text.Length <= Limit)
            {
                pending.Append(text);
                return;
            }
            pending = batch = new StringBuilder(text);
        }
        schedule(() =>
        {
            lock (gate)
            {
                if (pending == batch) pending = null;
            }
            consume(batch.ToString());
        });
    }
}
