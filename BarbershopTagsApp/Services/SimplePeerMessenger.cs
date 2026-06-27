using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BarbershopTagsApp.Models;

namespace BarbershopTagsApp.Services;

public sealed class SimplePeerMessenger : IAsyncDisposable
{
    private const int Port = 45888;
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("239.255.77.88");
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private UdpClient? _listener;
    private UdpClient? _sender;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;

    public event EventHandler<TagSelectionMessage>? TagSelectionReceived;

    public string LocalUserId { get; } = UserProfileSettings.GetOrCreateUserId();

    public async Task StartAsync()
    {
        try
        {
            _cts = new CancellationTokenSource();

            // Setup sender
            _sender = new UdpClient();
            _sender.JoinMulticastGroup(MulticastAddress);

            // Setup listener with SO_REUSEADDR to allow multiple instances
            _listener = new UdpClient();
            _listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
            _listener.JoinMulticastGroup(MulticastAddress);

            // Start receiving
            _receiveTask = ReceiveLoopAsync(_cts.Token);

            await Task.CompletedTask;
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException($"Failed to start UDP messaging on port {Port}. Port may be in use or blocked by firewall.", ex);
        }
    }

    public async Task BroadcastTagSelectionAsync(int tagId, string tagTitle, string arranger)
    {
        if (_sender == null)
            return;

        try
        {
            var message = new TagSelectionMessage
            {
                SenderId = LocalUserId,
                SenderName = UserProfileSettings.GetSharingName(),
                SenderPreferredParts = UserProfileSettings.GetPreferredParts().ToArray(),
                TagId = tagId,
                TagTitle = tagTitle,
                Arranger = arranger,
                TimestampUtc = DateTime.UtcNow
            };

            var envelope = new MessageEnvelope
            {
                SenderId = LocalUserId,
                SenderName = message.SenderName,
                Payload = JsonSerializer.Serialize(message, _jsonOptions)
            };

            var json = JsonSerializer.Serialize(envelope, _jsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);

            await _sender.SendAsync(bytes, bytes.Length, new IPEndPoint(MulticastAddress, Port));
        }
        catch
        {
            // Silently fail
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        if (_listener == null)
            return;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await _listener.ReceiveAsync(cancellationToken);
                var json = Encoding.UTF8.GetString(result.Buffer);

                var envelope = JsonSerializer.Deserialize<MessageEnvelope>(json, _jsonOptions);
                if (envelope == null || envelope.SenderId == LocalUserId)
                    continue;

                var tagMessage = JsonSerializer.Deserialize<TagSelectionMessage>(envelope.Payload, _jsonOptions);
                if (tagMessage != null)
                {
                    var senderName = string.IsNullOrWhiteSpace(tagMessage.SenderName)
                        ? envelope.SenderName
                        : tagMessage.SenderName;

                    TagSelectionReceived?.Invoke(this, tagMessage with { SenderName = senderName, SenderId = envelope.SenderId });
                }
            }
            catch when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Continue on errors
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();

        if (_receiveTask != null)
        {
            try { await _receiveTask; } catch { }
        }

        _listener?.Close();
        _sender?.Close();
        _cts?.Dispose();
    }

    private sealed class MessageEnvelope
    {
        public string SenderId { get; init; } = string.Empty;
        public string SenderName { get; init; } = string.Empty;
        public string Payload { get; init; } = string.Empty;
    }
}
