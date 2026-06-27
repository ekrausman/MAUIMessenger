using System.Text.Json.Serialization;

namespace BarbershopTagsApp.Models;

public sealed record TagSelectionMessage
{
    [JsonPropertyName("sender_id")]
    public string SenderId { get; init; } = string.Empty;

    [JsonPropertyName("sender_name")]
    public string SenderName { get; init; } = string.Empty;

    [JsonPropertyName("sender_parts")]
    public string[] SenderPreferredParts { get; init; } = [];

    [JsonPropertyName("tag_id")]
    public int TagId { get; init; }

    [JsonPropertyName("tag_title")]
    public string TagTitle { get; init; } = string.Empty;

    [JsonPropertyName("arranger")]
    public string Arranger { get; init; } = string.Empty;

    [JsonPropertyName("timestamp")]
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
}
