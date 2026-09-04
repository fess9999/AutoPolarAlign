using System.IO;

namespace AutoPolarAlign.NinaPlugin.Settings;

/// <summary>
/// Shared on-disk mechanics for the plugin's JSON state files (settings.json,
/// calibration.json): where they live, the write-temp-then-atomic-rename commit,
/// recovery from a leftover .tmp whose rename failed, and the persistence log both
/// of those write to when something goes wrong.
///
/// Split out of PluginSettings on 2026-09-01 when the learned calibration moved into
/// its own file — both stores need exactly this behaviour and it must not drift apart
/// between them.
/// </summary>
internal static class JsonFile
{
    /// <summary>%LocalAppData%\NINA\AutoPolarAlign — home of settings.json, calibration.json, Presets\ and logs\.</summary>
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NINA", "AutoPolarAlign");

    public static string TmpOf(string path) => path + ".tmp";

    /// <summary>
    /// Candidate payloads for <paramref name="path"/>, best first. A leftover .tmp newer
    /// than the committed file means a previous <see cref="TryWrite"/>'s write succeeded
    /// but its atomic rename didn't (seen for real on IMAGINGPC 2026-07-10 and again all
    /// through 2026-08-31, where every rename failed with UnauthorizedAccessException), so
    /// the .tmp holds the newer truth and is offered first. The caller tries each in turn,
    /// skipping any that won't deserialize, so a corrupt .tmp costs nothing.
    /// </summary>
    public static List<(string Json, bool FromTmp)> ReadCandidates(string path)
    {
        var candidates = new List<(string, bool)>();
        var tmp = TmpOf(path);

        try
        {
            if (File.Exists(tmp) &&
                (!File.Exists(path) || File.GetLastWriteTimeUtc(tmp) > File.GetLastWriteTimeUtc(path)))
                candidates.Add((File.ReadAllText(tmp), true));
        }
        catch { /* unreadable .tmp — the committed file below is the fallback */ }

        try
        {
            if (File.Exists(path)) candidates.Add((File.ReadAllText(path), false));
        }
        catch (Exception ex)
        {
            Log($"Read of {Path.GetFileName(path)} failed: {ex.GetType().Name}: {ex.Message}");
        }

        return candidates;
    }

    /// <summary>
    /// Promote a recovered .tmp to the committed file so the next load doesn't need the
    /// recovery path again. Best-effort: if the rename is what was failing in the first
    /// place it will fail again, and the caller already holds the correct state in memory.
    /// </summary>
    public static void TryCommitTmp(string path)
    {
        try { File.Move(TmpOf(path), path, overwrite: true); } catch { }
    }

    /// <summary>
    /// Commit <paramref name="json"/> to <paramref name="path"/> via a temp file and an
    /// atomic rename — an interleaved concurrent write or a mid-write crash can only
    /// corrupt the temp file, never the live file the next Load reads. Returns false and
    /// logs (never throws) if the commit failed; the written .tmp is then left in place
    /// for <see cref="ReadCandidates"/> to recover from.
    /// </summary>
    public static bool TryWrite(string path, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = TmpOf(path);
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log($"Save() failed to commit {Path.GetFileName(path)}: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // A Load() falling back to defaults and a Save() failing to commit are otherwise
    // invisible — no exception reaches the caller and the on-screen coefficient banner
    // still reads from the (correct) in-memory objects regardless. This is the only
    // record either happened, so it's written directly to disk rather than routed through
    // the VM's session log (which doesn't exist yet this early in startup, and which
    // Save() failures — called from deep inside AlignmentLoop — have no access to).
    public static void Log(string message)
    {
        try
        {
            var logDir = Path.Combine(Dir, "logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "settings_load_errors.log"),
                               $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n\n");
        }
        catch { }
    }
}
