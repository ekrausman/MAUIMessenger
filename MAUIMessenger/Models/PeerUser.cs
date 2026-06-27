namespace MAUIMessenger.Models;

public sealed class PeerUser
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public required string Endpoint { get; init; }

    public required DateTime LastSeenUtc { get; init; }

    public bool IsSelf { get; init; }
}
