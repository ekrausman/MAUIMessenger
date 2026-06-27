namespace BarbershopTagsApp.Models;

public sealed class BarbershopTagResult
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Arranger { get; init; } = string.Empty;
    public string Parts { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string SheetMusicUrl { get; init; } = string.Empty;
    public string SheetMusicType { get; init; } = string.Empty;

    public string ArrangerDisplay => string.IsNullOrWhiteSpace(Arranger) ? "Arranger unknown" : $"Arranger: {Arranger}";
    public string MetaDisplay => $"Parts: {Parts}  Type: {Type}";
}
