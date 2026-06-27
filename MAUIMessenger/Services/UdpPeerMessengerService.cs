using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MAUIMessenger.Models;
using Microsoft.Maui.ApplicationModel;
#if ANDROID
using Android.Bluetooth;
using Android.Content;
using Android.Net.Wifi;
using Java.Util;
#elif WINDOWS
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
#elif IOS || MACCATALYST
using Foundation;
using MultipeerConnectivity;
#endif

namespace MAUIMessenger.Services;

public sealed class UdpPeerMessengerService : IPeerMessengerService
{
    private const string AppId = "MAUI_LOCAL_MESSENGER_V1";
    private const int Port = 45877;
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("239.255.77.77");
    private static readonly TimeSpan PresenceInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PresenceTimeout = TimeSpan.FromSeconds(14);

    private readonly ConcurrentDictionary<string, PeerUser> _peers = new();
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly IReadOnlyList<TransportOptionInfo> _availableTransports;

    private CancellationTokenSource? _runCancellationSource;
    private UdpClient? _listener;
    private UdpClient? _sender;
    private Task? _receiveLoopTask;
    private Task? _presenceLoopTask;
    private Task? _pruneLoopTask;
    private PeerTransport _currentTransport = PeerTransport.LocalNetwork;
#if ANDROID
    private WifiManager.MulticastLock? _multicastLock;
    private static readonly UUID BluetoothServiceUuid = UUID.FromString("6d723ce8-18ac-4a69-95ce-a1f059af10a3");
    private readonly ConcurrentDictionary<string, AndroidBluetoothConnection> _androidBluetoothConnections = new();
    private BluetoothServerSocket? _androidBluetoothServerSocket;
    private Task? _androidBluetoothAcceptTask;
    private Task? _androidBluetoothConnectTask;
#elif WINDOWS
    private static readonly Guid WindowsBluetoothServiceGuid = Guid.Parse("6d723ce8-18ac-4a69-95ce-a1f059af10a3");
    private readonly ConcurrentDictionary<string, WindowsBluetoothConnection> _windowsBluetoothConnections = new();
    private RfcommServiceProvider? _windowsRfcommProvider;
    private StreamSocketListener? _windowsBluetoothListener;
    private Task? _windowsBluetoothConnectTask;
#elif IOS || MACCATALYST
    private const string AppleServiceType = "mauimsg";
    private readonly ConcurrentDictionary<string, MCPeerID> _appleConnectedPeers = new();
    private MCPeerID? _applePeerId;
    private MCSession? _appleSession;
    private MCNearbyServiceAdvertiser? _appleAdvertiser;
    private MCNearbyServiceBrowser? _appleBrowser;
    private AppleSessionDelegate? _appleSessionDelegate;
    private AppleAdvertiserDelegate? _appleAdvertiserDelegate;
    private AppleBrowserDelegate? _appleBrowserDelegate;
#endif

    public UdpPeerMessengerService()
    {
        var bluetoothSupported = IsBluetoothSupportedOnCurrentPlatform();
        _availableTransports =
        [
            new TransportOptionInfo { Transport = PeerTransport.LocalNetwork, DisplayName = "Local network", IsSupported = true },
            new TransportOptionInfo
            {
                Transport = PeerTransport.Bluetooth,
                DisplayName = bluetoothSupported ? "Bluetooth" : "Bluetooth (unsupported on this platform)",
                IsSupported = bluetoothSupported
            }
        ];

        LocalUser = new PeerUser
        {
            Id = $"{Environment.MachineName}-{Guid.NewGuid():N}",
            DisplayName = Environment.MachineName,
            Endpoint = "Local",
            LastSeenUtc = DateTime.UtcNow,
            IsSelf = true
        };
    }

    public PeerUser LocalUser { get; }

    public PeerTransport CurrentTransport => _currentTransport;

    public IReadOnlyList<TransportOptionInfo> AvailableTransports => _availableTransports;

    public event EventHandler<PeerUser>? PeerDiscoveredOrUpdated;

    public event EventHandler<string>? PeerRemoved;

    public event EventHandler<ChatMessage>? MessageReceived;

    public async Task SetTransportAsync(PeerTransport transport, CancellationToken cancellationToken)
    {
        if (transport == _currentTransport)
        {
            return;
        }

        if (!AvailableTransports.Any(option => option.Transport == transport && option.IsSupported))
        {
            throw new NotSupportedException($"Transport '{transport}' is not supported on this platform.");
        }

        var wasRunning = _runCancellationSource is not null;
        if (wasRunning)
        {
            await StopAsync(cancellationToken).ConfigureAwait(false);
        }

        _currentTransport = transport;

        if (wasRunning)
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_runCancellationSource is not null)
        {
            return;
        }

        if (!AvailableTransports.Any(option => option.Transport == _currentTransport && option.IsSupported))
        {
            throw new NotSupportedException($"Transport '{_currentTransport}' is not supported on this platform.");
        }

        _runCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        if (_currentTransport == PeerTransport.LocalNetwork)
        {
            _listener = CreateListener();
            _sender = CreateSender();
            AcquireMulticastLock();
            _receiveLoopTask = Task.Run(() => ReceiveLoopAsync(_runCancellationSource.Token), _runCancellationSource.Token);
        }
        else
        {
            await StartBluetoothTransportAsync(_runCancellationSource.Token).ConfigureAwait(false);
        }

        _presenceLoopTask = Task.Run(() => PresenceLoopAsync(_runCancellationSource.Token), _runCancellationSource.Token);
        _pruneLoopTask = Task.Run(() => PruneLoopAsync(_runCancellationSource.Token), _runCancellationSource.Token);

        await BroadcastPresenceAsync("hello", _runCancellationSource.Token).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_runCancellationSource is null)
        {
            return;
        }

        var localToken = _runCancellationSource.Token;

        if (!localToken.IsCancellationRequested)
        {
            await BroadcastPresenceAsync("goodbye", cancellationToken).ConfigureAwait(false);
        }

        _runCancellationSource.Cancel();

        if (_currentTransport == PeerTransport.LocalNetwork)
        {
            _listener?.Close();
            _sender?.Close();
            ReleaseMulticastLock();
        }
        else
        {
            await StopBluetoothTransportAsync().ConfigureAwait(false);
        }

        if (_receiveLoopTask is not null)
        {
            await WaitForCompletionAsync(_receiveLoopTask).ConfigureAwait(false);
            _receiveLoopTask = null;
        }

        if (_presenceLoopTask is not null)
        {
            await WaitForCompletionAsync(_presenceLoopTask).ConfigureAwait(false);
            _presenceLoopTask = null;
        }

        if (_pruneLoopTask is not null)
        {
            await WaitForCompletionAsync(_pruneLoopTask).ConfigureAwait(false);
            _pruneLoopTask = null;
        }

        _listener?.Dispose();
        _sender?.Dispose();
        _listener = null;
        _sender = null;

        _runCancellationSource.Dispose();
        _runCancellationSource = null;
    }

    public async Task SendMessageAsync(string message, IReadOnlyList<string> targetIds, CancellationToken cancellationToken)
    {
        if (_runCancellationSource is null)
        {
            throw new InvalidOperationException("Messenger is not running.");
        }

        var envelope = new NetworkEnvelope
        {
            AppId = AppId,
            MessageType = "chat",
            SenderId = LocalUser.Id,
            SenderName = LocalUser.DisplayName,
            TimestampUtc = DateTime.UtcNow,
            Body = message,
            TargetIds = targetIds.Count == 0 ? null : targetIds
        };

        await SendEnvelopeAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _sendLock.Dispose();
    }

    private static async Task WaitForCompletionAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static bool IsBluetoothSupportedOnCurrentPlatform()
    {
#if ANDROID || WINDOWS || IOS || MACCATALYST
        return true;
#else
        return false;
#endif
    }

    private void AcquireMulticastLock()
    {
#if ANDROID
        var context = global::Android.App.Application.Context;
        var wifiManager = (WifiManager?)context.GetSystemService(Context.WifiService);
        if (wifiManager is null)
        {
            throw new InvalidOperationException("Wi-Fi manager is unavailable.");
        }

        _multicastLock ??= wifiManager.CreateMulticastLock("MAUIMessengerMulticastLock");
        _multicastLock.SetReferenceCounted(false);
        if (!_multicastLock.IsHeld)
        {
            _multicastLock.Acquire();
        }
#endif
    }

    private void ReleaseMulticastLock()
    {
#if ANDROID
        if (_multicastLock?.IsHeld == true)
        {
            _multicastLock.Release();
        }
#endif
    }

    private static UdpClient CreateSender()
    {
        var sender = new UdpClient(AddressFamily.InterNetwork)
        {
            MulticastLoopback = false
        };
        sender.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
        return sender;
    }

    private static UdpClient CreateListener()
    {
        var listener = new UdpClient(AddressFamily.InterNetwork)
        {
            ExclusiveAddressUse = false
        };

        listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
        listener.JoinMulticastGroup(MulticastAddress);
        return listener;
    }

    private async Task PresenceLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PresenceInterval);

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            await BroadcastPresenceAsync("hello", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PruneLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            var staleThreshold = DateTime.UtcNow - PresenceTimeout;
            foreach (var peer in _peers.ToArray())
            {
                if (peer.Value.LastSeenUtc >= staleThreshold)
                {
                    continue;
                }

                if (_peers.TryRemove(peer.Key, out _))
                {
                    PeerRemoved?.Invoke(this, peer.Key);
                }
            }
        }
    }

    private async Task BroadcastPresenceAsync(string messageType, CancellationToken cancellationToken)
    {
        var envelope = new NetworkEnvelope
        {
            AppId = AppId,
            MessageType = messageType,
            SenderId = LocalUser.Id,
            SenderName = LocalUser.DisplayName,
            TimestampUtc = DateTime.UtcNow,
            Body = null,
            TargetIds = null
        };

        await SendEnvelopeAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendEnvelopeAsync(NetworkEnvelope envelope, CancellationToken cancellationToken)
    {
        if (_currentTransport == PeerTransport.LocalNetwork)
        {
            await SendEnvelopeUdpAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SendEnvelopeBluetoothAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendEnvelopeUdpAsync(NetworkEnvelope envelope, CancellationToken cancellationToken)
    {
        if (_sender is null)
        {
            throw new InvalidOperationException("Local-network transport is not running.");
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, _jsonOptions);
        var endpoint = new IPEndPoint(MulticastAddress, Port);

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _sender.SendAsync(payload, endpoint, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _listener!.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            var envelope = TryParseEnvelope(result.Buffer);
            if (envelope is null)
            {
                continue;
            }

            if (!string.Equals(envelope.AppId, AppId, StringComparison.Ordinal) ||
                string.Equals(envelope.SenderId, LocalUser.Id, StringComparison.Ordinal))
            {
                continue;
            }

            ProcessEnvelope(envelope, result.RemoteEndPoint.Address.ToString());
        }
    }

    private NetworkEnvelope? TryParseEnvelope(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<NetworkEnvelope>(payload, _jsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private NetworkEnvelope? TryParseEnvelope(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<NetworkEnvelope>(payload, _jsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void ProcessEnvelope(NetworkEnvelope envelope, string endpoint)
    {
        switch (envelope.MessageType)
        {
            case "hello":
                UpsertPeer(envelope, endpoint);
                break;
            case "goodbye":
                RemovePeer(envelope.SenderId);
                break;
            case "chat":
                UpsertPeer(envelope, endpoint);
                HandleChat(envelope);
                break;
        }
    }

    private void UpsertPeer(NetworkEnvelope envelope, string endpoint)
    {
        var peer = new PeerUser
        {
            Id = envelope.SenderId,
            DisplayName = envelope.SenderName,
            Endpoint = endpoint,
            LastSeenUtc = DateTime.UtcNow,
            IsSelf = false
        };

        _peers.AddOrUpdate(peer.Id, peer, (_, _) => peer);
        PeerDiscoveredOrUpdated?.Invoke(this, peer);
    }

    private void RemovePeer(string peerId)
    {
        if (_peers.TryRemove(peerId, out _))
        {
            PeerRemoved?.Invoke(this, peerId);
        }
    }

    private void HandleChat(NetworkEnvelope envelope)
    {
        var targetIds = envelope.TargetIds ?? [];
        if (targetIds.Count > 0 && !targetIds.Contains(LocalUser.Id, StringComparer.Ordinal))
        {
            return;
        }

        var isBroadcast = targetIds.Count == 0;
        var message = new ChatMessage
        {
            SenderId = envelope.SenderId,
            SenderDisplayName = envelope.SenderName,
            Text = envelope.Body ?? string.Empty,
            TimestampUtc = envelope.TimestampUtc,
            IsLocal = false,
            IsBroadcast = isBroadcast,
            RecipientSummary = isBroadcast ? "All users" : "Targeted"
        };

        MessageReceived?.Invoke(this, message);
    }

    private async Task StartBluetoothTransportAsync(CancellationToken cancellationToken)
    {
#if ANDROID
        await EnsureAndroidBluetoothRuntimeAccessAsync().ConfigureAwait(false);

        var adapter = BluetoothAdapter.DefaultAdapter;
        if (adapter is null)
        {
            throw new NotSupportedException("Bluetooth is not available on this device.");
        }

        if (!adapter.IsEnabled)
        {
            throw new InvalidOperationException("Bluetooth is turned off. Enable Bluetooth and try again.");
        }

        _androidBluetoothServerSocket = adapter.ListenUsingInsecureRfcommWithServiceRecord("MAUIMessenger", BluetoothServiceUuid);
        _androidBluetoothAcceptTask = Task.Run(() => AndroidBluetoothAcceptLoopAsync(cancellationToken), cancellationToken);
        _androidBluetoothConnectTask = Task.Run(() => AndroidBluetoothConnectLoopAsync(adapter, cancellationToken), cancellationToken);
        await Task.CompletedTask.ConfigureAwait(false);
#elif WINDOWS
        await StartWindowsBluetoothTransportAsync(cancellationToken).ConfigureAwait(false);
#elif IOS || MACCATALYST
        await StartAppleBluetoothTransportAsync().ConfigureAwait(false);
#else
        await Task.CompletedTask.ConfigureAwait(false);
        throw new NotSupportedException("Bluetooth transport is not supported on this platform.");
#endif
    }

    private async Task StopBluetoothTransportAsync()
    {
#if ANDROID
        _androidBluetoothServerSocket?.Close();
        _androidBluetoothServerSocket?.Dispose();
        _androidBluetoothServerSocket = null;

        if (_androidBluetoothAcceptTask is not null)
        {
            await WaitForCompletionAsync(_androidBluetoothAcceptTask).ConfigureAwait(false);
            _androidBluetoothAcceptTask = null;
        }

        if (_androidBluetoothConnectTask is not null)
        {
            await WaitForCompletionAsync(_androidBluetoothConnectTask).ConfigureAwait(false);
            _androidBluetoothConnectTask = null;
        }

        foreach (var connection in _androidBluetoothConnections.Values)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _androidBluetoothConnections.Clear();
#elif WINDOWS
        await StopWindowsBluetoothTransportAsync().ConfigureAwait(false);
#elif IOS || MACCATALYST
        await StopAppleBluetoothTransportAsync().ConfigureAwait(false);
#else
        await Task.CompletedTask.ConfigureAwait(false);
#endif
    }

    private async Task SendEnvelopeBluetoothAsync(NetworkEnvelope envelope, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(envelope, _jsonOptions);

#if ANDROID
        foreach (var connection in _androidBluetoothConnections.Values)
        {
            await connection.SendAsync(payload, cancellationToken).ConfigureAwait(false);
        }
#elif WINDOWS
        foreach (var connection in _windowsBluetoothConnections.Values)
        {
            await connection.SendAsync(payload, cancellationToken).ConfigureAwait(false);
        }
#elif IOS || MACCATALYST
        if (_appleSession is null || _appleSession.ConnectedPeers.Length == 0)
        {
            return;
        }

        var data = NSData.FromString(payload, NSStringEncoding.UTF8);
        _appleSession.SendData(data, _appleSession.ConnectedPeers, MCSessionSendDataMode.Reliable, out var error);
        if (error is not null)
        {
            throw new InvalidOperationException($"Bluetooth send failed: {error.LocalizedDescription}");
        }
#else
        await Task.CompletedTask.ConfigureAwait(false);
        throw new NotSupportedException("Bluetooth transport is not supported on this platform.");
#endif
    }

#if ANDROID
    private async Task AndroidBluetoothAcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            BluetoothSocket? socket = null;
            try
            {
                socket = _androidBluetoothServerSocket?.Accept();
                if (socket is null)
                {
                    continue;
                }

                _ = HandleAndroidBluetoothSocketAsync(socket, cancellationToken);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Java.IO.IOException)
            {
                socket?.Dispose();
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task AndroidBluetoothConnectLoopAsync(BluetoothAdapter adapter, CancellationToken cancellationToken)
    {
        await TryConnectToAndroidBondedDevicesAsync(adapter, cancellationToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            await TryConnectToAndroidBondedDevicesAsync(adapter, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TryConnectToAndroidBondedDevicesAsync(BluetoothAdapter adapter, CancellationToken cancellationToken)
    {
        if (adapter.BondedDevices is null)
        {
            return;
        }

        foreach (var device in adapter.BondedDevices)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_androidBluetoothConnections.ContainsKey(device.Address))
            {
                continue;
            }

            BluetoothSocket? socket = null;
            try
            {
                socket = device.CreateInsecureRfcommSocketToServiceRecord(BluetoothServiceUuid);
                socket.Connect();
                _ = HandleAndroidBluetoothSocketAsync(socket, cancellationToken);
            }
            catch (Java.IO.IOException)
            {
                socket?.Dispose();
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task HandleAndroidBluetoothSocketAsync(BluetoothSocket socket, CancellationToken cancellationToken)
    {
        var address = socket.RemoteDevice?.Address ?? Guid.NewGuid().ToString("N");
        var connection = new AndroidBluetoothConnection(address, socket);

        if (_androidBluetoothConnections.TryGetValue(address, out var existing))
        {
            await existing.DisposeAsync().ConfigureAwait(false);
        }

        _androidBluetoothConnections[address] = connection;

        try
        {
            while (!cancellationToken.IsCancellationRequested && connection.IsConnected)
            {
                var line = await connection.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                var envelope = TryParseEnvelope(line);
                if (envelope is null)
                {
                    continue;
                }

                if (!string.Equals(envelope.AppId, AppId, StringComparison.Ordinal) ||
                    string.Equals(envelope.SenderId, LocalUser.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                var endpoint = socket.RemoteDevice?.Name is { Length: > 0 } deviceName
                    ? $"{deviceName} ({address})"
                    : $"Bluetooth {address}";
                ProcessEnvelope(envelope, endpoint);
            }
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            _androidBluetoothConnections.TryRemove(address, out _);
        }
    }

    private static async Task EnsureAndroidBluetoothRuntimeAccessAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                var connect = await Permissions.RequestAsync<BluetoothConnectPermission>();
                var scan = await Permissions.RequestAsync<BluetoothScanPermission>();
                if (connect != PermissionStatus.Granted || scan != PermissionStatus.Granted)
                {
                    throw new UnauthorizedAccessException("Bluetooth permissions are required to use Bluetooth transport.");
                }

                return;
            }

            var location = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            if (location != PermissionStatus.Granted)
            {
                throw new UnauthorizedAccessException("Location permission is required for Bluetooth discovery on this Android version.");
            }
        });
    }

    private sealed class AndroidBluetoothConnection : IAsyncDisposable
    {
        private readonly BluetoothSocket _socket;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public AndroidBluetoothConnection(string address, BluetoothSocket socket)
        {
            Address = address;
            _socket = socket;
            _reader = new StreamReader(socket.InputStream, Encoding.UTF8);
            _writer = new StreamWriter(socket.OutputStream, Encoding.UTF8) { AutoFlush = true };
        }

        public string Address { get; }

        public bool IsConnected => _socket.IsConnected;

        public async Task<string?> ReadAsync(CancellationToken cancellationToken)
        {
            return await _reader.ReadLineAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _writer.WriteLineAsync(payload).WaitAsync(cancellationToken).ConfigureAwait(false);
                await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            _socket.Close();
            _reader.Dispose();
            _writer.Dispose();
            _socket.Dispose();
            _writeLock.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BluetoothConnectPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
        [
            (global::Android.Manifest.Permission.BluetoothConnect, true)
        ];
    }

    private sealed class BluetoothScanPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
        [
            (global::Android.Manifest.Permission.BluetoothScan, true)
        ];
    }
#endif

#if WINDOWS
    private async Task StartWindowsBluetoothTransportAsync(CancellationToken cancellationToken)
    {
        var serviceId = RfcommServiceId.FromUuid(WindowsBluetoothServiceGuid);
        _windowsRfcommProvider = await RfcommServiceProvider.CreateAsync(serviceId);
        _windowsBluetoothListener = new StreamSocketListener();
        _windowsBluetoothListener.ConnectionReceived += OnWindowsBluetoothConnectionReceived;
        await _windowsBluetoothListener.BindServiceNameAsync(
            _windowsRfcommProvider.ServiceId.AsString(),
            SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);
        _windowsRfcommProvider.StartAdvertising(_windowsBluetoothListener, true);

        _windowsBluetoothConnectTask = Task.Run(() => WindowsBluetoothConnectLoopAsync(cancellationToken), cancellationToken);
    }

    private async Task StopWindowsBluetoothTransportAsync()
    {
        if (_windowsBluetoothListener is not null)
        {
            _windowsBluetoothListener.ConnectionReceived -= OnWindowsBluetoothConnectionReceived;
            _windowsBluetoothListener.Dispose();
            _windowsBluetoothListener = null;
        }

        _windowsRfcommProvider?.StopAdvertising();
        _windowsRfcommProvider = null;

        if (_windowsBluetoothConnectTask is not null)
        {
            await WaitForCompletionAsync(_windowsBluetoothConnectTask).ConfigureAwait(false);
            _windowsBluetoothConnectTask = null;
        }

        foreach (var connection in _windowsBluetoothConnections.Values)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _windowsBluetoothConnections.Clear();
    }

    private void OnWindowsBluetoothConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        _ = HandleWindowsBluetoothSocketAsync(
            args.Socket.Information.RemoteAddress?.DisplayName ?? Guid.NewGuid().ToString("N"),
            args.Socket,
            _runCancellationSource?.Token ?? CancellationToken.None);
    }

    private async Task WindowsBluetoothConnectLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            var selector = RfcommDeviceService.GetDeviceSelector(RfcommServiceId.FromUuid(WindowsBluetoothServiceGuid));
            var devices = await DeviceInformation.FindAllAsync(selector);
            foreach (var device in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_windowsBluetoothConnections.ContainsKey(device.Id))
                {
                    continue;
                }

                var service = await RfcommDeviceService.FromIdAsync(device.Id);
                if (service is null)
                {
                    continue;
                }

                try
                {
                    var socket = new StreamSocket();
                    await socket.ConnectAsync(
                        service.ConnectionHostName,
                        service.ConnectionServiceName,
                        SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);
                    _ = HandleWindowsBluetoothSocketAsync(device.Id, socket, cancellationToken);
                }
                catch
                {
                }
                finally
                {
                    service.Dispose();
                }
            }
        }
    }

    private async Task HandleWindowsBluetoothSocketAsync(string connectionId, StreamSocket socket, CancellationToken cancellationToken)
    {
        var connection = new WindowsBluetoothConnection(connectionId, socket);
        if (_windowsBluetoothConnections.TryGetValue(connectionId, out var existing))
        {
            await existing.DisposeAsync().ConfigureAwait(false);
        }

        _windowsBluetoothConnections[connectionId] = connection;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await connection.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                var envelope = TryParseEnvelope(line);
                if (envelope is null)
                {
                    continue;
                }

                if (!string.Equals(envelope.AppId, AppId, StringComparison.Ordinal) ||
                    string.Equals(envelope.SenderId, LocalUser.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                ProcessEnvelope(envelope, $"Bluetooth {connectionId}");
            }
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            _windowsBluetoothConnections.TryRemove(connectionId, out _);
        }
    }

    private sealed class WindowsBluetoothConnection : IAsyncDisposable
    {
        private readonly StreamSocket _socket;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public WindowsBluetoothConnection(string id, StreamSocket socket)
        {
            Id = id;
            _socket = socket;
            _reader = new StreamReader(socket.InputStream.AsStreamForRead(), Encoding.UTF8);
            _writer = new StreamWriter(socket.OutputStream.AsStreamForWrite(), Encoding.UTF8) { AutoFlush = true };
        }

        public string Id { get; }

        public async Task<string?> ReadAsync(CancellationToken cancellationToken)
        {
            return await _reader.ReadLineAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _writer.WriteLineAsync(payload).WaitAsync(cancellationToken).ConfigureAwait(false);
                await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            _reader.Dispose();
            _writer.Dispose();
            _socket.Dispose();
            _writeLock.Dispose();
            return ValueTask.CompletedTask;
        }
    }
#endif

#if IOS || MACCATALYST
    private Task StartAppleBluetoothTransportAsync()
    {
        _applePeerId = new MCPeerID(LocalUser.DisplayName);
        _appleSession = new MCSession(_applePeerId);

        _appleSessionDelegate = new AppleSessionDelegate(this);
        _appleSession.Delegate = _appleSessionDelegate;

        _appleAdvertiserDelegate = new AppleAdvertiserDelegate(this);
        _appleAdvertiser = new MCNearbyServiceAdvertiser(_applePeerId, null, AppleServiceType)
        {
            Delegate = _appleAdvertiserDelegate
        };
        _appleAdvertiser.StartAdvertisingPeer();

        _appleBrowserDelegate = new AppleBrowserDelegate(this);
        _appleBrowser = new MCNearbyServiceBrowser(_applePeerId, AppleServiceType)
        {
            Delegate = _appleBrowserDelegate
        };
        _appleBrowser.StartBrowsingForPeers();

        return Task.CompletedTask;
    }

    private Task StopAppleBluetoothTransportAsync()
    {
        _appleAdvertiser?.StopAdvertisingPeer();
        _appleBrowser?.StopBrowsingForPeers();

        _appleAdvertiser?.Dispose();
        _appleBrowser?.Dispose();
        _appleSession?.Dispose();

        _appleAdvertiser = null;
        _appleBrowser = null;
        _appleSession = null;
        _applePeerId = null;
        _appleSessionDelegate = null;
        _appleAdvertiserDelegate = null;
        _appleBrowserDelegate = null;
        _appleConnectedPeers.Clear();

        return Task.CompletedTask;
    }

    private void HandleAppleBluetoothData(MCPeerID peerId, NSData data)
    {
        var payload = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
        if (string.IsNullOrWhiteSpace(payload))
        {
            return;
        }

        var envelope = TryParseEnvelope(payload);
        if (envelope is null)
        {
            return;
        }

        if (!string.Equals(envelope.AppId, AppId, StringComparison.Ordinal) ||
            string.Equals(envelope.SenderId, LocalUser.Id, StringComparison.Ordinal))
        {
            return;
        }

        ProcessEnvelope(envelope, $"Bluetooth {peerId.DisplayName}");
    }

    private sealed class AppleSessionDelegate : MCSessionDelegate
    {
        private readonly UdpPeerMessengerService _service;

        public AppleSessionDelegate(UdpPeerMessengerService service)
        {
            _service = service;
        }

        public override void DidChangeState(MCSession session, MCPeerID peerID, MCSessionState state)
        {
            if (state == MCSessionState.Connected)
            {
                _service._appleConnectedPeers[peerID.DisplayName] = peerID;
                return;
            }

            _service._appleConnectedPeers.TryRemove(peerID.DisplayName, out _);
        }

        public override void DidReceiveData(MCSession session, NSData data, MCPeerID peerID)
        {
            _service.HandleAppleBluetoothData(peerID, data);
        }

        public override void DidReceiveStream(MCSession session, NSInputStream stream, string streamName, MCPeerID peerID)
        {
        }

        public override void DidStartReceivingResource(MCSession session, string resourceName, MCPeerID peerID, NSProgress progress)
        {
        }

        public override void DidFinishReceivingResource(MCSession session, string resourceName, MCPeerID peerID, NSUrl localUrl, NSError error)
        {
        }

        public override void DidReceiveCertificate(MCSession session, MCPeerID peerID, NSArray certificate, Action<bool> certificateHandler)
        {
            certificateHandler(true);
        }
    }

    private sealed class AppleAdvertiserDelegate : MCNearbyServiceAdvertiserDelegate
    {
        private readonly UdpPeerMessengerService _service;

        public AppleAdvertiserDelegate(UdpPeerMessengerService service)
        {
            _service = service;
        }

        public override void DidReceiveInvitationFromPeer(
            MCNearbyServiceAdvertiser advertiser,
            MCPeerID peerID,
            NSData context,
            Action<bool, MCSession> invitationHandler)
        {
            invitationHandler(true, _service._appleSession!);
        }
    }

    private sealed class AppleBrowserDelegate : MCNearbyServiceBrowserDelegate
    {
        private readonly UdpPeerMessengerService _service;

        public AppleBrowserDelegate(UdpPeerMessengerService service)
        {
            _service = service;
        }

        public override void FoundPeer(MCNearbyServiceBrowser browser, MCPeerID peerID, NSDictionary info)
        {
            if (_service._appleSession is null)
            {
                return;
            }

            browser.InvitePeer(peerID, _service._appleSession, null, 10);
        }

        public override void LostPeer(MCNearbyServiceBrowser browser, MCPeerID peerID)
        {
            _service._appleConnectedPeers.TryRemove(peerID.DisplayName, out _);
        }
    }
#endif
}
