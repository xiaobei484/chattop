using System.Net.WebSockets;
using System.Text;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>长连接：断了自动重连，退避到 8 秒就不再加大。</summary>
public sealed class WsClient : IDisposable
{
    private readonly string _url;
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public event Action<Envelope>? MessageReceived;
    public event Action<bool>? StateChanged;

    public bool IsConnected => _socket?.State == WebSocketState.Open;
    public bool Wanted { get; private set; }

    public WsClient(string url) => _url = url;

    public void Start()
    {
        if (Wanted) return;
        Wanted = true;
        _cts = new CancellationTokenSource();
        _ = LoopAsync(_cts.Token);
    }

    public void Stop()
    {
        Wanted = false;
        try { _cts?.Cancel(); } catch { }
        try { _socket?.Abort(); } catch { }
        _socket?.Dispose();
        _socket = null;
        StateChanged?.Invoke(false);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var backoff = 1000;

        while (Wanted && !ct.IsCancellationRequested)
        {
            var reconnect = true;
            try
            {
                _socket = new ClientWebSocket();
                await _socket.ConnectAsync(new Uri(_url), ct);
                StateChanged?.Invoke(true);

                await SendAsync(new Envelope { Type = MsgType.Hello, Time = Clock.NowMs() });
                backoff = 1000;

                var buffer = new byte[8192];
                while (_socket is { State: WebSocketState.Open } && !ct.IsCancellationRequested)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(buffer, ct);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            reconnect = true;
                            break;
                        }
                        ms.Write(buffer, 0, result.Count);
                        if (ms.Length > 256 * 1024) { reconnect = true; break; }
                    }
                    while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close) break;

                    var text = Encoding.UTF8.GetString(ms.ToArray());
                    Envelope? env = null;
                    try { env = Json.From<Envelope>(text); } catch { }
                    if (env is not null) MessageReceived?.Invoke(env);
                }
            }
            catch { /* 网络抖一下很正常 */ }

            StateChanged?.Invoke(false);
            try { _socket?.Dispose(); } catch { }
            _socket = null;

            if (!Wanted || ct.IsCancellationRequested) break;
            if (!reconnect) break;

            try { await Task.Delay(backoff, ct); } catch { break; }
            backoff = Math.Min(backoff * 2, 8000);
        }
    }

    public async Task SendAsync(Envelope env)
    {
        var socket = _socket;
        if (socket is not { State: WebSocketState.Open }) return;

        var payload = Encoding.UTF8.GetBytes(Json.To(env));
        await _sendGate.WaitAsync();
        try
        {
            await socket.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { }
        finally
        {
            _sendGate.Release();
        }
    }

    public void Dispose()
    {
        Stop();
        _sendGate.Dispose();
    }
}
