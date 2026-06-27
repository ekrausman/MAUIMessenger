using BarbershopTagsApp.Models;
using BarbershopTagsApp.Services;
using System.Collections.ObjectModel;

namespace BarbershopTagsApp;

public partial class MainPage : ContentPage
{
	private readonly BarbershopTagsApiClient _apiClient = new();
	private SimplePeerMessenger? _messenger;
	private readonly ObservableCollection<TagSelection> _nearbySelections = new();

	public MainPage()
	{
		InitializeComponent();
		TagsList.ItemsSource = _apiClient.Results;
		NearbySelectionsList.ItemsSource = _nearbySelections;

		try
		{
			_messenger = new SimplePeerMessenger();
			_messenger.TagSelectionReceived += OnTagSelectionReceived;
			_ = StartMessengerAsync();
		}
		catch (Exception ex)
		{
			// Log but don't crash - app can still work without peer messaging
			System.Diagnostics.Debug.WriteLine($"Messenger initialization failed: {ex.Message}");
		}
	}

	private async Task StartMessengerAsync()
	{
		try
		{
			await _messenger.StartAsync();
		}
		catch (Exception ex)
		{
			// Show alert but don't block app startup
			MainThread.BeginInvokeOnMainThread(async () =>
			{
				await DisplayAlertAsync("Peer Messaging Disabled", 
					$"Could not start peer messaging: {ex.Message}\n\nYou can still search and view tags.", 
					"OK");
			});
		}
	}

	private void OnTagSelectionReceived(object? sender, TagSelectionMessage message)
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			var existingSelection = _nearbySelections.FirstOrDefault(s => s.UserId == message.SenderId);
			if (existingSelection != null)
			{
				_nearbySelections.Remove(existingSelection);
			}

			_nearbySelections.Add(new TagSelection
			{
				UserId = message.SenderId,
				UserDisplayName = string.IsNullOrWhiteSpace(message.SenderName) ? "Unknown Singer" : message.SenderName,
				PreferredPartsDisplay = UserProfileSettings.ToDisplayString(message.SenderPreferredParts),
				TagId = message.TagId,
				TagTitle = message.TagTitle,
				Arranger = message.Arranger,
				SelectedAtUtc = message.TimestampUtc
			});

			NearbyUsersHeader.Text = $"Nearby Users ({_nearbySelections.Count})";
		});
	}

	private async void OnSearchClicked(object? sender, EventArgs e)
	{
		var query = SearchEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(query))
		{
			await DisplayAlertAsync("Search required", "Enter a title or arranger to search.", "OK");
			return;
		}

		SetSearching(true);
		try
		{
			await _apiClient.SearchTagsWithSheetMusicAsync(query);
			SelectedTagLabel.Text = _apiClient.Results.Count == 0
				? "No sheet music matches were returned."
				: "Select a tag to view sheet music.";
			SheetMusicWebView.Source = null;
		}
		catch (HttpRequestException ex)
		{
			await DisplayAlertAsync("Search failed", ex.Message, "OK");
		}
		catch (InvalidOperationException ex)
		{
			await DisplayAlertAsync("Search failed", ex.Message, "OK");
		}
		finally
		{
			SetSearching(false);
		}
	}

	private async void OnTagSelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (e.CurrentSelection.FirstOrDefault() is not BarbershopTagResult tag)
		{
			return;
		}

		if (string.IsNullOrWhiteSpace(tag.SheetMusicUrl))
		{
			SelectedTagLabel.Text = $"{tag.Title} has no sheet music URL.";
			SheetMusicWebView.Source = null;
			return;
		}

		SelectedTagLabel.Text = $"Loading sheet music for: {tag.Title}";

		// Broadcast tag selection to nearby users
		await BroadcastTagSelectionAsync(tag);

		await LoadSheetMusicAsync(tag);
	}

	private async Task BroadcastTagSelectionAsync(BarbershopTagResult tag)
	{
		try
		{
			if (_messenger != null)
			{
				await _messenger.BroadcastTagSelectionAsync(tag.Id, tag.Title, tag.Arranger);
			}
		}
		catch
		{
			// Silently fail if broadcast doesn't work
		}
	}

	private async Task LoadSheetMusicAsync(BarbershopTagResult tag)
	{
		try
		{
			PdfLoadingIndicator.IsVisible = true;
			PdfLoadingIndicator.IsRunning = true;
			SheetMusicWebView.IsVisible = false;

			var fileType = GetFileType(tag.SheetMusicUrl, tag.SheetMusicType);

			if (fileType == FileType.Pdf)
			{
				await LoadPdfInlineAsync(tag.SheetMusicUrl, tag.Title);
			}
			else if (fileType == FileType.Image)
			{
				await LoadImageInlineAsync(tag.SheetMusicUrl, tag.Title);
			}
			else
			{
				// Fallback to direct URL for unknown types
				SheetMusicWebView.Source = new UrlWebViewSource { Url = tag.SheetMusicUrl };
				SheetMusicWebView.IsVisible = true;
			}

			SelectedTagLabel.Text = $"Showing sheet music for: {tag.Title}";
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Load failed", $"Could not load sheet music: {ex.Message}", "OK");
			SelectedTagLabel.Text = $"Failed to load: {tag.Title}";
		}
		finally
		{
			PdfLoadingIndicator.IsVisible = false;
			PdfLoadingIndicator.IsRunning = false;
		}
	}

	private enum FileType { Pdf, Image, Unknown }

	private static FileType GetFileType(string url, string apiType)
	{
		// Check API type attribute first
		var type = apiType.ToLowerInvariant();
		if (type == "pdf")
			return FileType.Pdf;

		if (type is "gif" or "png" or "jpg" or "jpeg" or "tif" or "tiff" or "bmp")
			return FileType.Image;

		// Fallback to URL extension
		var urlLower = url.ToLowerInvariant();
		if (urlLower.EndsWith(".pdf"))
			return FileType.Pdf;

		if (urlLower.EndsWith(".gif") || urlLower.EndsWith(".png") || 
			urlLower.EndsWith(".jpg") || urlLower.EndsWith(".jpeg") ||
			urlLower.EndsWith(".tif") || urlLower.EndsWith(".tiff") || 
			urlLower.EndsWith(".bmp"))
			return FileType.Image;

		return FileType.Unknown;
	}

	private async Task LoadPdfInlineAsync(string pdfUrl, string title)
	{
		using var httpClient = new HttpClient();
		var pdfBytes = await httpClient.GetByteArrayAsync(pdfUrl);
		var base64Pdf = Convert.ToBase64String(pdfBytes);

		var htmlContent = $@"
<!DOCTYPE html>
<html>
<head>
	<meta charset='utf-8'>
	<meta name='viewport' content='width=device-width, initial-scale=1'>
	<title>{title}</title>
	<style>
		body {{
			margin: 0;
			padding: 0;
			overflow: hidden;
		}}
		embed {{
			width: 100%;
			height: 100vh;
		}}
	</style>
</head>
<body>
	<embed src='data:application/pdf;base64,{base64Pdf}' type='application/pdf' />
</body>
</html>";

		SheetMusicWebView.Source = new HtmlWebViewSource { Html = htmlContent };
		SheetMusicWebView.IsVisible = true;
	}

	private async Task LoadImageInlineAsync(string imageUrl, string title)
	{
		using var httpClient = new HttpClient();
		var imageBytes = await httpClient.GetByteArrayAsync(imageUrl);
		var base64Image = Convert.ToBase64String(imageBytes);

		// Detect MIME type from URL extension
		var mimeType = GetMimeType(imageUrl);

		var htmlContent = $@"
<!DOCTYPE html>
<html>
<head>
	<meta charset='utf-8'>
	<meta name='viewport' content='width=device-width, initial-scale=1'>
	<title>{title}</title>
	<style>
		body {{
			margin: 0;
			padding: 0;
			display: flex;
			justify-content: center;
			align-items: center;
			background-color: #f5f5f5;
			min-height: 100vh;
		}}
		img {{
			max-width: 100%;
			max-height: 100vh;
			object-fit: contain;
			box-shadow: 0 2px 8px rgba(0,0,0,0.1);
		}}
	</style>
</head>
<body>
	<img src='data:{mimeType};base64,{base64Image}' alt='{title}' />
</body>
</html>";

		SheetMusicWebView.Source = new HtmlWebViewSource { Html = htmlContent };
		SheetMusicWebView.IsVisible = true;
	}

	private static string GetMimeType(string url)
	{
		var extension = Path.GetExtension(url).ToLowerInvariant();
		return extension switch
		{
			".gif" => "image/gif",
			".png" => "image/png",
			".jpg" or ".jpeg" => "image/jpeg",
			".tif" or ".tiff" => "image/tiff",
			".bmp" => "image/bmp",
			_ => "image/png" // default fallback
		};
	}

	private void SetSearching(bool isSearching)
	{
		SearchIndicator.IsVisible = isSearching;
		SearchIndicator.IsRunning = isSearching;
		SearchEntry.IsEnabled = !isSearching;
		TagsList.IsEnabled = !isSearching;
	}
}
