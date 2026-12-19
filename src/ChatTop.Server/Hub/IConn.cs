namespace ChatTop.Server.Hub;

/// <summary>
/// 一条"在线连接"的抽象。WebSocket 和 HTTP 长轮询都实现它，
/// 在线表、转发、各条业务逻辑都只认这个接口，不关心底下是哪种传输。
/// </summary>
public interface IConn
{
    string Id { get; }
    string UserId { get; set; }
    string DeviceId { get; set; }
    string Nickname { get; set; }

    /// <summary>这条连接还能不能收消息。</summary>
    bool IsOpen { get; }

    Task SendAsync(string json);
    Task CloseAsync(string reason);
    void Abort();
}
