using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

/// <summary>Reads the profile's stored dietary tags. Any unreadable token makes the whole value unreadable.</summary>
public static class DietaryTagParser
{
    /// <summary>Parses a comma-separated tag list; returns false when a token is not a known tag.</summary>
    public static bool TryParse(string? stored, out IReadOnlySet<DietaryTag> tags)
    {
        var set = new HashSet<DietaryTag>();
        tags = set;
        if (string.IsNullOrWhiteSpace(stored))
            return true;
        foreach (var raw in stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<DietaryTag>(raw, ignoreCase: true, out var tag) || !Enum.IsDefined(tag))
            {
                set.Clear();
                return false;
            }
            if (tag != DietaryTag.None)
                set.Add(tag);
        }
        tags = set;
        return true;
    }
}
