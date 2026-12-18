using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatTop.Shared;

/// <summary>两端共用的消息类型常量。</summary>
public static class MsgType
{
    public const string Hello = "hello";            // 客户端 -> 服务端：上线
    public const string Welcome = "welcome";        // 服务端 -> 客户端：上线成功，带在线快照
    public const string Presence = "presence";      // 服务端 -> 客户端：某人上下线
    public const string Chat = "chat";              // 单聊
    public const string GroupChat = "group_chat";   // 群聊
    public const string Ack = "ack";                // 服务端回执
    public const string AutoReply = "auto_reply";   // 对方不在线，自动回复
    public const string Error = "error";
    public const string FriendRequest = "friend_request";
    public const string FriendAccept = "friend_accept";
    public const string GroupInvite = "group_invite";
    public const string Kick = "kick";
}

/// <summary>线上传的包。字段尽量宽，省得为每种消息写一个类。</summary>
public sealed class Envelope
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("from")] public string? From { get; set; }
    [JsonPropertyName("fromName")] public string? FromName { get; set; }
    [JsonPropertyName("to")] public string? To { get; set; }
    [JsonPropertyName("groupId")] public string? GroupId { get; set; }
    [JsonPropertyName("groupName")] public string? GroupName { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("time")] public long Time { get; set; }
    [JsonPropertyName("online")] public List<string>? Online { get; set; }
    [JsonPropertyName("members")] public List<string>? Members { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("ok")] public bool? Ok { get; set; }
}

/// <summary>协议里的时间统一用毫秒时间戳。</summary>
public static class Clock
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string To<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? From<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
