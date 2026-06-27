namespace MAUIMessenger.Models;

public sealed class ChatMessage
{
    public required string SenderId { get; init; }

    public required string SenderDisplayName { get; init; }

    public required string Text { get; init; }

    public required DateTime TimestampUtc { get; init; }

    public bool IsLocal { get; init; }

    public bool IsBroadcast { get; init; }

    public string RecipientSummary { get; init; } = "All users";
}
