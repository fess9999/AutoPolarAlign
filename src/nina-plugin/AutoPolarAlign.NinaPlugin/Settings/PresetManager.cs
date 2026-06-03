using System.IO;

namespace AutoPolarAlign.NinaPlugin.Settings;

public static class PresetManager
{
    public static readonly string PresetsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NINA", "AutoPolarAlign", "Presets");

    private static string FilePath(string name) =>
        Path.Combine(PresetsDir, Sanitize(name) + ".json");

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
    }

    public static IReadOnlyList<string> GetNames()
    {
        if (!Directory.Exists(PresetsDir)) return [];
        return [.. Directory.GetFiles(PresetsDir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
    }

    public static void Save(AlignPreset preset)
    {
        Directory.CreateDirectory(PresetsDir);
        File.WriteAllText(FilePath(preset.Name), preset.ToJson());
    }

    public static AlignPreset? Load(string name)
    {
        var path = FilePath(name);
        if (!File.Exists(path)) return null;
        return AlignPreset.FromJson(File.ReadAllText(path));
    }

    public static void Delete(string name)
    {
        var path = FilePath(name);
        if (File.Exists(path)) File.Delete(path);
    }
}
