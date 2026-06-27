using System.Collections.ObjectModel;
using System.Xml.Linq;
using BarbershopTagsApp.Models;

namespace BarbershopTagsApp.Services;

public sealed class BarbershopTagsApiClient
{
    private static readonly HttpClient HttpClient = new();
    private const string Endpoint = "https://www.barbershoptags.com/api.php";

    public ObservableCollection<BarbershopTagResult> Results { get; } = new();

    public async Task SearchTagsWithSheetMusicAsync(string query)
    {
        var encodedQuery = Uri.EscapeDataString(query);
        var requestUri = $"{Endpoint}?q={encodedQuery}&SheetMusic=Yes&n=50&Sortby=Title&fldlist=id,Title,Arranger,Parts,Type,SheetMusic";

        var xml = await HttpClient.GetStringAsync(requestUri);
        var document = XDocument.Parse(xml);

        var parsed = document.Root?
            .Elements("tag")
            .Select(ParseTag)
            .Where(tag => !string.IsNullOrWhiteSpace(tag.SheetMusicUrl))
            .ToList() ?? [];

        Results.Clear();
        foreach (var tag in parsed)
        {
            Results.Add(tag);
        }
    }

    private static BarbershopTagResult ParseTag(XElement tagElement)
    {
        var idText = tagElement.Element("id")?.Value;
        if (!int.TryParse(idText, out var id))
        {
            throw new InvalidOperationException("The API returned an invalid tag id.");
        }

        var sheetMusicElement = tagElement.Element("SheetMusic");
        var sheetMusicUrl = sheetMusicElement?.Value?.Trim() ?? string.Empty;
        var sheetMusicType = sheetMusicElement?.Attribute("type")?.Value?.Trim() ?? string.Empty;

        return new BarbershopTagResult
        {
            Id = id,
            Title = tagElement.Element("Title")?.Value?.Trim() ?? string.Empty,
            Arranger = tagElement.Element("Arranger")?.Value?.Trim() ?? string.Empty,
            Parts = tagElement.Element("Parts")?.Value?.Trim() ?? "Unknown",
            Type = tagElement.Element("Type")?.Value?.Trim() ?? "Unknown",
            SheetMusicUrl = sheetMusicUrl,
            SheetMusicType = sheetMusicType
        };
    }
}
