using System.Collections.Concurrent;

namespace ChatTop.Server.Hub;

/// <summary>
/// 长轮询连接：没有 socket，消息进本地队列，等下一次 /api/im/poll 来取。
/// 语义和 WebSocket 连接一致——登记在在线表里，就能被转发、能广播在线状态。
/// </summary>
public class PollConn : IConn
{
    // 单个连接最多堆这么多帧，超了直接丢：说明客户端已经停了，不能让它把内存吃满
    private const int MaxQueue = 400;

    private readonly ConcurrentQueue<string> _outbox = new();
    private volatile TaskCompletionSource<bool> _signal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile bool _closed;

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string CloseReason { get; private set; } = "";

    public bool IsOpen => !_closed;

    public Task SendAsync(string json)
    {
        if (_closed) return Task.CompletedTask;
        if (_outbox.Count < MaxQueue)
        {
            _outbox.Enqueue(json);
            _signal.TrySetResult(true);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// 取走积压的帧；没货就挂起最多 wait，等到一帧就立刻返回。
    /// 空列表代表这一轮没有新消息，客户端直接再来一轮。
    /// </summary>
    public async Task<List<string>> DrainAsync(int max, TimeSpan wait, CancellationToken ct)
    {
        var list = new List<string>();
        DrainInto(list, max);
        if (list.Count > 0)
        {
            // 上一轮的信号可能还没清掉，这里补一次，免得下一轮空转
            ResetSignalIfDone();
            return list;
        }

        var signal = _signal;
        try
        {
            await Task.WhenAny(signal.Task, Task.Delay(wait, ct));
        }
        catch (OperationCanceledException)
        {
            return list;
        }

        DrainInto(list, max);
        ResetSignalIfDone();
        return list;
    }

    /// <summary>信号是"一次性闹钟"：响过就换新的，否则下一次等待会被立刻唤醒成空转。</summary>
    private void ResetSignalIfDone()
    {
        if (_signal.Task.IsCompleted)
            _signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void DrainInto(List<string> list, int max)
    {
        while (list.Count < max && _outbox.TryDequeue(out var json))
            list.Add(json);
    }

    public Task CloseAsync(string reason)
    {
        CloseReason = reason;
        _closed = true;
        _signal.TrySetResult(true); // 叫醒正在挂起的 poll，好让它把"被下线"回给客户端
        return Task.CompletedTask;
    }

    public void Abort() => _closed = true;
}
