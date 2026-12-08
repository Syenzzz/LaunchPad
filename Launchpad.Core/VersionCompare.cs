namespace Launchpad.Core;

public static class VersionCompare
{
    public static bool IsNewer(string? candidateTag, string? currentVersion)
    {
        if (!TryParse(candidateTag, out var candidate) || !TryParse(currentVersion, out var current))
        {
            return false;
        }

        return candidate > current;
    }

    public static bool TryExtractTagFromReleaseUrl(string? location, out string tag)
    {
        tag = "";
        if (string.IsNullOrWhiteSpace(location))
        {
            return false;
        }

        const string marker = "/releases/tag/";
        var index = location.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return false;
        }

        var candidate = location[(index + marker.Length)..].Trim();
        var stop = candidate.IndexOfAny(['?', '#', '/']);
        if (stop >= 0)
        {
            candidate = candidate[..stop];
        }

        candidate = Uri.UnescapeDataString(candidate).Trim();
        if (!TryParse(candidate, out _))
        {
            return false;
        }

        tag = candidate;
        return true;
    }

    public static bool TryParse(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        var suffixIndex = cleaned.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
        {
            cleaned = cleaned[..suffixIndex];
        }

        var parts = cleaned.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 4)
        {
            return false;
        }

        var nums = new int[3];
        for (var i = 0; i < Math.Min(3, parts.Length); i++)
        {
            if (!int.TryParse(parts[i], out nums[i]) || nums[i] < 0)
            {
                return false;
            }
        }

        version = new Version(nums[0], nums[1], nums[2]);
        return true;
    }
}
