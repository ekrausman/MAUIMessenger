using Microsoft.Maui.Storage;

namespace BarbershopTagsApp.Services;

public static class UserProfileSettings
{
    private const string UserIdKey = "profile.user-id";
    private const string SharingNameKey = "profile.sharing-name";
    private const string PreferredPartsKey = "profile.preferred-parts";
    private static readonly string[] AllowedParts = ["Tenor", "Lead", "Bari", "Bass"];

    public static string GetOrCreateUserId()
    {
        var existing = Preferences.Default.Get(UserIdKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }

        var generated = Guid.NewGuid().ToString("N");
        Preferences.Default.Set(UserIdKey, generated);
        return generated;
    }

    public static string GetSharingName()
    {
        var rawName = Preferences.Default.Get(SharingNameKey, string.Empty)?.Trim();
        return string.IsNullOrWhiteSpace(rawName) ? "Anonymous Singer" : rawName;
    }

    public static void SetSharingName(string name)
    {
        Preferences.Default.Set(SharingNameKey, name.Trim());
    }

    public static IReadOnlyList<string> GetPreferredParts()
    {
        var raw = Preferences.Default.Get(PreferredPartsKey, string.Empty);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var selectedParts = raw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizePart)
            .Where(static part => part is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return AllowedParts.Where(selectedParts.Contains).ToArray();
    }

    public static void SetPreferredParts(IEnumerable<string> parts)
    {
        var normalized = parts
            .Select(NormalizePart)
            .Where(static part => part is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ordered = AllowedParts.Where(normalized.Contains);
        Preferences.Default.Set(PreferredPartsKey, string.Join(",", ordered));
    }

    public static string ToDisplayString(IEnumerable<string> parts)
    {
        var values = parts.Where(static part => !string.IsNullOrWhiteSpace(part)).ToArray();
        return values.Length == 0 ? "Unspecified" : string.Join(", ", values);
    }

    private static string? NormalizePart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return AllowedParts.FirstOrDefault(part => part.Equals(value, StringComparison.OrdinalIgnoreCase));
    }
}
