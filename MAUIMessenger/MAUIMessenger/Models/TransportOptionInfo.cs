namespace MAUIMessenger.Models;

public enum PeerTransport
{
    LocalNetwork,
    Bluetooth
}

public sealed class TransportOptionInfo
{
    public required PeerTransport Transport { get; init; }

    public required string DisplayName { get; init; }

    public bool IsSupported { get; init; }
}
