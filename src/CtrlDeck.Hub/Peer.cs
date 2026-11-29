using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace CtrlDeck.Hub;

/// <summary>
/// One WebSocket connection. Sends go through a bounded queue drained by a single send loop,
/// so callers never block (and may send while holding the hub lock).
/// </summary>
internal sealed class Peer
{
    private const int MaxMessageBytes = 8 * 1024 * 1024;   // album art / icons as data URLs
    private const int OutboxCapacity = 2000;

    private readonly WebSocket _ws;
    private readonly TimeProvider _time;
    private readonly Channel<string> _outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(OutboxCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,   // TryWrite fails when full → we drop the peer
    });
    private long _lastReceived;
    private WebSocketCloseStatus _closeStatus = WebSocketCloseStatus.NormalClosure;
    private string _closeDescription = "";

    public Peer(WebSocket ws, string name, TimeProvider time)
    {
        _ws = ws;
        _time = time;
        Name = name;
        _lastReceived = time.GetTimestamp();
        SendLoop = Task.Run(SendLoopAsync);
    }

    public string Name { get; set; }

    public Task SendLoop { get; }

    public TimeSpan SinceLastReceived => _time.GetElapsedTime(Interlocked.Read(ref _lastReceived));

    /// <summary>Queues a text frame. A peer that cannot keep up is aborted (it reconnects and gets a snapshot).</summary>
    public bool Send(string json)
    {
        if (_outbox.Writer.TryWrite(json)) return true;
        Abort();
        return false;
    }

    /// <summary>Sends what is queued, then a close frame.</summary>
    public void RequestClose(WebSocketCloseStatus status, string description)
    {
        _closeStatus = status;
        _closeDescription = description;
        _outbox.Writer.TryComplete();
    }

    public void Abort()
    {
        _outbox.Writer.TryComplete();
        _ws.Abort();
    }

    public WebSocketState State => _ws.State;

    private async Task SendLoopAsync()
    {
        try
        {
            await foreach (var msg in _outbox.Reader.ReadAllAsync().ConfigureAwait(false))
                await _ws.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);

            if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync(_closeStatus, _closeDescription, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // connection is gone; the receive side notices and cleans up
        }
    }

    /// <summary>Next text message, or null when the socket closed, broke or sent something unacceptable.</summary>
    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            using var ms = new MemoryStream();
            while (true)
            {
                var r = await _ws.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, r.Count);
                if (ms.Length > MaxMessageBytes)
                {
                    RequestClose(WebSocketCloseStatus.MessageTooBig, "message too big");
                    return null;
                }

                if (!r.EndOfMessage) continue;
                Interlocked.Exchange(ref _lastReceived, _time.GetTimestamp());
                if (r.MessageType != WebSocketMessageType.Text)
                {
                    ms.SetLength(0);
                    continue;   // binary frames are not part of the protocol
                }

                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
