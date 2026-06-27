# Barbershop Tags Sheet Music Viewer

A .NET MAUI app for searching and viewing Barbershop Tags sheet music using the BarbershopTags.com API.

## Features

- **Search**: Search tags by title, alternative title, or arranger name
- **Filter**: Automatically filters to show only tags with sheet music available
- **Inline PDF Viewing**: Downloads and displays PDF sheet music inline using base64-embedded WebView
- **Inline Image Viewing**: Supports PNG, GIF, JPEG, TIF, and BMP image formats
- **Smart Detection**: Automatically detects file type from API metadata or URL extension
- **Peer-to-Peer Sharing**: See what tags nearby users are viewing in real-time via UDP multicast

## How It Works

### Peer-to-Peer Communication

The app uses UDP multicast messaging to share tag selections with other nearby users:

1. **Automatic Discovery**: When you select a tag, it's broadcast to all other app instances on the local network
2. **Real-Time Updates**: The "Nearby Users" section shows what tags others are currently viewing
3. **No Server Required**: Direct peer-to-peer communication using multicast group 239.255.77.88:45888
4. **Privacy**: Only tag selection data is shared (tag ID, title, arranger) - no personal information or sheet music content

**How to use:**
- Run the app on multiple devices on the same local network
- Select a tag on one device
- Watch it appear in the "Nearby Users" section on other devices
- Click the expander to see the full list of nearby users' selections

### Inline PDF Display

The app implements inline PDF viewing without requiring third-party PDF libraries:

1. **Detection**: Checks if the sheet music file is a PDF by examining the file type attribute from the API
2. **Download**: Fetches the PDF file via HTTP
3. **Embed**: Converts the PDF to base64 and embeds it in an HTML document with a native `<embed>` tag
4. **Display**: Shows the HTML in a WebView, which uses the platform's native PDF viewer

### Inline Image Display

For image formats (PNG, GIF, JPEG, TIF, BMP):

1. **Detection**: Identifies image formats from API type attribute or file extension
2. **Download**: Fetches the image file via HTTP
3. **Embed**: Converts to base64 with proper MIME type detection
4. **Display**: Renders in HTML with responsive styling (centered, max-width/height, shadow effect)

This approach works because:
- Windows WebView2 has built-in PDF rendering support
- Base64 image embedding works across all platforms
- No external dependencies or commercial licenses required
- Sheet music is cached in memory during the viewing session

### API Integration

Uses the BarbershopTags.com public API:
- Endpoint: `https://www.barbershoptags.com/api.php`
- Search with `q` parameter for title/arranger queries
- Filters to `SheetMusic=Yes` for entries with available sheet music
- Parses XML responses to extract tag details and file URLs

## Project Structure

```
BarbershopTagsApp/
├── Models/
│   ├── BarbershopTagResult.cs       # Data model for search results
│   ├── TagSelection.cs               # Model for nearby user selections
│   └── TagSelectionMessage.cs        # P2P message format
├── Services/
│   ├── BarbershopTagsApiClient.cs   # API client with XML parsing
│   └── SimplePeerMessenger.cs        # UDP multicast messenger
├── MainPage.xaml                     # UI layout with nearby users section
├── MainPage.xaml.cs                  # UI logic, PDF/image handling, and P2P
└── MauiProgram.cs                    # App configuration
```

## Usage

1. Enter a search term (song title or arranger name)
2. Click "Search" to query the API
3. Select a tag from the results list
4. View the sheet music inline in the viewer below

## Technical Notes

- Targets .NET 10 with Windows 10.0.19041.0 by default
- Can be extended to Android/iOS by setting `EnableMobileTargets=true`
- Uses XAML source generation for improved build performance
- PDF viewing relies on platform WebView capabilities
