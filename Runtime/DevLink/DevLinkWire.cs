using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexEngine.DevLink;

/// <summary>
/// What both ends of the link between a game and the editor agree on (Docs/PlayInEditor.md): a message is its length (u32, little-endian)
/// and that many bytes of UTF-8 JSON, one object. The first one is the editor's hello with the token; nothing else is read before it.
/// </summary>
public static class DevLinkWire
{
    /// <summary>Raised when a message changes its meaning; both ends must have the same.</summary>
    public const int Version = 1;
    /// <summary>The most bytes a message may have: the hello, one to the game, one to the editor (a picture of the window).</summary>
    public const int MostHello = 4096, MostToGame = 1 << 20, MostToEditor = 48 << 20;
    /// <summary>The environment variables the editor starts a game with: the pipe's name, the token, the file a state is carried over in, and "1" when it is to be taken up.</summary>
    public const string PipeVariable = "CODEX_DEVLINK", TokenVariable = "CODEX_DEVLINK_TOKEN", StateVariable = "CODEX_DEVLINK_STATE", RestoreVariable = "CODEX_DEVLINK_RESTORE";

    static readonly JsonDocumentOptions Strict = new() { MaxDepth = 32 };

    public static byte[] Pack(JsonObject message)
    {
        var stream = new MemoryStream();
        stream.Write(stackalloc byte[4]);
        using (var json = new Utf8JsonWriter(stream)) message.WriteTo(json);
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)(bytes.Length - 4));
        return bytes;
    }

    /// <summary>The next message, waited for; null when the other end has gone. One that is too long or not an object throws: the link is then given up.</summary>
    public static async Task<(JsonObject Message, int Bytes)> Read(Stream from, int most, CancellationToken stop)
    {
        var head = new byte[4];
        if (await from.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, stop).ConfigureAwait(false) < 4) return default;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(head);
        if (length == 0 || length > (uint)most) throw new InvalidDataException($"a message of {length} bytes, at most {most} are taken");
        var body = new byte[length];
        if (await from.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, stop).ConfigureAwait(false) < body.Length) return default;
        try { return (JsonNode.Parse(body, documentOptions: Strict) as JsonObject ?? throw new InvalidDataException("a message that is no object"), body.Length); }
        catch (JsonException e) { throw new InvalidDataException("a message that is no JSON: " + e.Message, e); }
    }
}

/// <summary>
/// One end of an open link: messages are read and written by tasks of its own, so neither the game's frame nor the editor's ever waits
/// for the other. What has come in is taken with <see cref="TryTake"/>. Both queues are bounded: a full one coming in stops the reading,
/// one going out that the other end does not read closes the link.
/// </summary>
public sealed class DevLinkChannel : IDisposable
{
    const int MostWaiting = 1024;
    /// <summary>Of what can be left out (a measurement, a watched value) no more is queued than this many bytes.</summary>
    const long Slack = 4 << 20;

    readonly Stream stream;
    readonly int mostIn;
    readonly long mostOut;
    readonly Queue<(JsonObject Message, int Bytes)> came = new();
    readonly Queue<byte[]> going = new();
    readonly SemaphoreSlim room = new(0), work = new(0);
    readonly CancellationTokenSource stop = new();
    long inBytes, outBytes;
    bool readerWaits;
    volatile bool open = true;
    int waiting;

    public bool Open => open;
    /// <summary>Why it closed, or null when the other end simply went.</summary>
    public string Trouble { get; private set; }
    /// <summary>Ends when the link does.</summary>
    public Task Closed { get; }

    /// <param name="stream">Read and written at the same time; the channel's from now on.</param>
    /// <param name="mostIn">The most bytes of a message that is taken.</param>
    public DevLinkChannel(Stream stream, int mostIn, long mostOut = 2L * DevLinkWire.MostToEditor)
    {
        this.stream = stream; this.mostIn = mostIn; this.mostOut = mostOut;
        Closed = Task.WhenAll(Task.Run(Reading), Task.Run(Writing));
    }

    async Task Reading()
    {
        try
        {
            while (open)
            {
                var (message, bytes) = await DevLinkWire.Read(stream, mostIn, stop.Token).ConfigureAwait(false);
                if (message == null) break;
                bool full;
                lock (came)
                {
                    came.Enqueue((message, bytes));
                    inBytes += bytes;
                    Volatile.Write(ref waiting, came.Count);
                    full = readerWaits = came.Count >= MostWaiting || inBytes >= 2L * mostIn;
                }
                if (full) await room.WaitAsync(stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch (InvalidDataException e) { Trouble ??= e.Message; }
        Close();
    }

    async Task Writing()
    {
        try
        {
            while (open)
            {
                await work.WaitAsync(stop.Token).ConfigureAwait(false);
                byte[] next;
                lock (going) if (!going.TryDequeue(out next)) continue;
                await stream.WriteAsync(next, stop.Token).ConfigureAwait(false);
                lock (going) outBytes -= next.Length;
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        Close();
    }

    /// <summary>The oldest message not taken yet; false, at the cost of one read, when there is none.</summary>
    public bool TryTake(out JsonObject message)
    {
        message = null;
        if (Volatile.Read(ref waiting) == 0) return false;
        lock (came)
        {
            (message, int bytes) = came.Dequeue();
            inBytes -= bytes;
            Volatile.Write(ref waiting, came.Count);
            if (readerWaits && came.Count < MostWaiting / 2 && inBytes < mostIn) { readerWaits = false; room.Release(); }
        }
        return true;
    }

    /// <summary>Sends a message, from any thread; it does not wait.</summary>
    /// <param name="spare">It may be left out when much is waiting to be sent already.</param>
    /// <returns>Whether it was queued.</returns>
    public bool Send(JsonObject message, bool spare = false)
    {
        if (!open) return false;
        if (spare) lock (going) if (outBytes > Slack) return false;
        var bytes = DevLinkWire.Pack(message);
        lock (going)
        {
            if (outBytes > 0 && outBytes + bytes.Length > mostOut) Trouble ??= "the other end does not read what it is sent";
            else { going.Enqueue(bytes); outBytes += bytes.Length; work.Release(); return true; }
        }
        Close();
        return false;
    }

    /// <summary>Lets what is queued go out, for this long at most, then closes.</summary>
    public void Finish(int milliseconds)
    {
        long until = Environment.TickCount64 + milliseconds;
        while (open && Environment.TickCount64 < until)
        {
            lock (going) if (outBytes == 0) break;
            Thread.Sleep(5);
        }
        Close();
    }

    void Close()
    {
        if (!open) return;
        open = false;
        try { stop.Cancel(); } catch (ObjectDisposedException) { }
        stream.Dispose();
    }

    public void Dispose() => Close();
}
