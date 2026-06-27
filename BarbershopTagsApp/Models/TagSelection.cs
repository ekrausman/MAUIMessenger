namespace BarbershopTagsApp.Models;

public sealed class TagSelection
{
    public required string UserId { get; init; }
    public required string UserDisplayName { get; init; }
    public required string PreferredPartsDisplay { get; init; }
    public required int TagId { get; init; }
    public required string TagTitle { get; init; }
    public required string Arranger { get; init; }
    public required DateTime SelectedAtUtc { get; init; }
}
