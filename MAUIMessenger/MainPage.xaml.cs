using System.Collections.ObjectModel;
using MAUIMessenger.Models;
using MAUIMessenger.Services;

namespace MAUIMessenger;

public partial class MainPage : ContentPage
{
	private const int MaxMessages = 250;
	private readonly IPeerMessengerService _peerMessengerService;
	private bool _isStarted;
	private bool _isChangingTransport;
	private bool _isUpdatingSelection;

	public MainPage(IPeerMessengerService peerMessengerService)
	{
		InitializeComponent();
		_peerMessengerService = peerMessengerService;
		BindingContext = this;
		LocalUserLabel.Text = $"{_peerMessengerService.LocalUser.DisplayName} ({_peerMessengerService.LocalUser.Id[..8]})";

		foreach (var option in _peerMessengerService.AvailableTransports)
		{
			TransportOptions.Add(option);
		}

		TransportPicker.SelectedItem = TransportOptions.FirstOrDefault(option => option.Transport == _peerMessengerService.CurrentTransport);

		_peerMessengerService.PeerDiscoveredOrUpdated += OnPeerDiscoveredOrUpdated;
		_peerMessengerService.PeerRemoved += OnPeerRemoved;
		_peerMessengerService.MessageReceived += OnMessageReceived;
	}

	public ObservableCollection<TransportOptionInfo> TransportOptions { get; } = [];

	public ObservableCollection<PeerUser> NearbyUsers { get; } = [];

	public ObservableCollection<ChatMessage> Messages { get; } = [];

	protected override async void OnAppearing()
	{
		base.OnAppearing();

		if (_isStarted)
		{
			return;
		}

		try
		{
			await _peerMessengerService.StartAsync(CancellationToken.None);
			_isStarted = true;
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Startup failed", ex.Message, "OK");
		}
	}

	protected override async void OnDisappearing()
	{
		base.OnDisappearing();

		if (!_isStarted)
		{
			return;
		}

		await _peerMessengerService.StopAsync(CancellationToken.None);
		_isStarted = false;
	}

	private void OnPeerDiscoveredOrUpdated(object? sender, PeerUser peer)
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			var existing = NearbyUsers.FirstOrDefault(user => user.Id == peer.Id);
			if (existing is null)
			{
				NearbyUsers.Add(peer);
			}
			else
			{
				var index = NearbyUsers.IndexOf(existing);
				NearbyUsers[index] = peer;
			}
		});
	}

	private void OnPeerRemoved(object? sender, string peerId)
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			var existing = NearbyUsers.FirstOrDefault(user => user.Id == peerId);
			if (existing is not null)
			{
				NearbyUsers.Remove(existing);
			}
		});
	}

	private void OnMessageReceived(object? sender, ChatMessage message)
	{
		MainThread.BeginInvokeOnMainThread(() => AddMessage(message));
	}

	private async void OnSendClicked(object? sender, EventArgs e)
	{
		var text = MessageEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}

		IReadOnlyList<string> targetIds = BroadcastSwitch.IsToggled
			? []
			: NearbyUsersCollection.SelectedItems.OfType<PeerUser>().Select(user => user.Id).ToArray();

		if (!BroadcastSwitch.IsToggled && targetIds.Count == 0)
		{
			await DisplayAlertAsync("No recipients", "Select one or more users, or enable broadcast.", "OK");
			return;
		}

		try
		{
			await _peerMessengerService.SendMessageAsync(text, targetIds, CancellationToken.None);
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Send failed", ex.Message, "OK");
			return;
		}

		AddMessage(new ChatMessage
		{
			SenderId = _peerMessengerService.LocalUser.Id,
			SenderDisplayName = _peerMessengerService.LocalUser.DisplayName,
			Text = text,
			TimestampUtc = DateTime.UtcNow,
			IsLocal = true,
			IsBroadcast = BroadcastSwitch.IsToggled,
			RecipientSummary = BroadcastSwitch.IsToggled
				? "All users"
				: string.Join(", ", NearbyUsersCollection.SelectedItems.OfType<PeerUser>().Select(user => user.DisplayName))
		});

		MessageEntry.Text = string.Empty;
		if (!BroadcastSwitch.IsToggled)
		{
			NearbyUsersCollection.SelectedItems.Clear();
		}
	}

	private void OnNearbyUsersSelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (_isUpdatingSelection)
		{
			return;
		}

		if (BroadcastSwitch.IsToggled)
		{
			_isUpdatingSelection = true;
			NearbyUsersCollection.SelectedItems.Clear();
			_isUpdatingSelection = false;
		}
	}

	private void OnBroadcastSwitchToggled(object? sender, ToggledEventArgs e)
	{
		if (e.Value)
		{
			_isUpdatingSelection = true;
			NearbyUsersCollection.SelectedItems.Clear();
			_isUpdatingSelection = false;
		}
	}

	private async void OnTransportChanged(object? sender, EventArgs e)
	{
		if (_isChangingTransport)
		{
			return;
		}

		if (TransportPicker.SelectedItem is not TransportOptionInfo selected)
		{
			return;
		}

		if (selected.Transport == _peerMessengerService.CurrentTransport)
		{
			return;
		}

		if (!selected.IsSupported)
		{
			await DisplayAlertAsync("Transport unavailable", $"{selected.DisplayName} is not supported on this platform.", "OK");
			_isChangingTransport = true;
			TransportPicker.SelectedItem = TransportOptions.FirstOrDefault(option => option.Transport == _peerMessengerService.CurrentTransport);
			_isChangingTransport = false;
			return;
		}

		try
		{
			await _peerMessengerService.SetTransportAsync(selected.Transport, CancellationToken.None);
			NearbyUsers.Clear();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Transport unavailable", ex.Message, "OK");
			_isChangingTransport = true;
			TransportPicker.SelectedItem = TransportOptions.FirstOrDefault(option => option.Transport == _peerMessengerService.CurrentTransport);
			_isChangingTransport = false;
		}
	}

	private void AddMessage(ChatMessage message)
	{
		Messages.Add(message);
		if (Messages.Count > MaxMessages)
		{
			Messages.RemoveAt(0);
		}

		if (Messages.Count > 0)
		{
			MessagesCollection.ScrollTo(Messages[^1], position: ScrollToPosition.End, animate: true);
		}
	}
}
