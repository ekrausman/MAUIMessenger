using MAUIMessenger.Models;

namespace MAUIMessenger.Services;

public interface IPeerMessengerService : IAsyncDisposable
{
    PeerUser LocalUser { get; }

    PeerTransport CurrentTransport { get; }

    IReadOnlyList<TransportOptionInfo> AvailableTransports { get; }

    event EventHandler<PeerUser>? PeerDiscoveredOrUpdated;

    event EventHandler<string>? PeerRemoved;

    event EventHandler<ChatMessage>? MessageReceived;

    Task SetTransportAsync(PeerTransport transport, CancellationToken cancellationToken);

    Task StartAsync(CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);

    Task SendMessageAsync(string message, IReadOnlyList<string> targetIds, CancellationToken cancellationToken);
}
