using System.Text.Json.Serialization;

namespace MAUIMessenger.Models;

public sealed class NetworkEnvelope
{
    [JsonPropertyName("appId")]
    public required string AppId { get; init; }

    [JsonPropertyName("messageType")]
    public required string MessageType { get; init; }

    [JsonPropertyName("senderId")]
    public required string SenderId { get; init; }

    [JsonPropertyName("senderName")]
    public required string SenderName { get; init; }

    [JsonPropertyName("timestampUtc")]
    public required DateTime TimestampUtc { get; init; }

    [JsonPropertyName("body")]
    public string? Body { get; init; }

    [JsonPropertyName("targetIds")]
    public IReadOnlyList<string>? TargetIds { get; init; }
}
