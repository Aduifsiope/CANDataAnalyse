using System.Globalization;

namespace CanDataAnalyse.Devices.Recording;

public static class OnlineAscRecordingSetLocator
{
    public static IReadOnlyList<string>? Locate(string selectedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedPath);
        var path = Path.GetFullPath(selectedPath);
        if (!Path.GetExtension(path).Equals(".asc", StringComparison.OrdinalIgnoreCase))
            return null;

        var name = Path.GetFileNameWithoutExtension(path);
        var partMarker = name.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
        if (partMarker >= 0 && name.Length == partMarker + 9 &&
            int.TryParse(name.AsSpan(partMarker + 5), NumberStyles.None,
                CultureInfo.InvariantCulture, out var partIndex) && partIndex > 0)
        {
            var prefix = name[..partMarker];
            var directory = Path.GetDirectoryName(path)!;
            var volumes = Directory.EnumerateFiles(directory, "*.asc")
                .Where(candidate => IsPartOfSet(candidate, prefix))
                .OrderBy(candidate => PartIndex(candidate))
                .ToArray();
            return Array.AsReadOnly(volumes);
        }

        return name.EndsWith(".standard", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(OnlineAscStandardCodec.MetadataPath(path))
            ? Array.AsReadOnly(new[] { path })
            : null;
    }

    private static bool IsPartOfSet(string path, string prefix)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length == prefix.Length + 9 &&
            name.StartsWith(prefix + ".part", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name.AsSpan(prefix.Length + 5), NumberStyles.None,
                CultureInfo.InvariantCulture, out var index) && index > 0;
    }

    private static int PartIndex(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return int.Parse(name.AsSpan(name.Length - 4), CultureInfo.InvariantCulture);
    }
}
