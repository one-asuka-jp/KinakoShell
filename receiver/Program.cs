using KinakoShell;

var key = Environment.GetEnvironmentVariable("KINAKO_WRITE_KEY");
if (key?.Length != 64 || !key.All(Uri.IsHexDigit))
    throw new InvalidOperationException("Set KINAKO_WRITE_KEY to 32 random bytes in hex.");
await using var receiver = new LiveReceiver(key);
await receiver.RunAsync();
