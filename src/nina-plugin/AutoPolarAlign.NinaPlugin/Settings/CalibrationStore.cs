using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

using AstroCore.Persistence;

namespace AutoPolarAlign.NinaPlugin.Settings;

/// <summary>
/// Everything the loop learns about the mechanism: the AZ/ALT steps-per-arcmin sample
/// buffers and the ALT backlash (dead travel) sample buffer. Persisted in its own
/// calibration.json next to settings.json.
///
/// <para><b>Why its own file (2026-09-01).</b> Settings and calibration have different
/// writers, different lifetimes and different failure costs. settings.json is written by
/// the UI thread on every field edit and every preset load; calibration.json only by
/// AlignmentLoop, several times per run, as it learns. Sharing one document meant every
/// learned sample rewrote the whole settings file and every settings edit rewrote the
/// learned buffers — so a single failing write took the other's data with it, and the
/// two writers contended on one lock and one file handle.</para>
///
/// <para>That is not hypothetical: on the imaging PC 2026-08-31 every Save() from 22:04:59
/// onward failed with <c>UnauthorizedAccessException: Access to the path is denied</c> on
/// the rename over settings.json, so that night's learned samples (AZ n=9→17, ALT n=7→12)
/// never reached the committed file and survived only in the leftover .tmp. With the
/// files split, a settings.json that can't be committed no longer costs a night of
/// learning.</para>
///
/// <para>This type is also deliberately a plain data object — no INotifyPropertyChanged,
/// no property setters that save. That is what made the earlier mid-deserialize clobber
/// possible in PluginSettings (see <c>_suppressSave</c> there); there is nothing here for
/// System.Text.Json to trip on.</para>
/// </summary>
public class CalibrationStore
{
    public static string FilePath => Path.Combine(ApaFiles.Store.Dir, "calibration.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    // Own lock, separate from PluginSettings' — the whole point is that a learned sample
    // and a settings edit no longer wait on (or clobber) each other.
    private static readonly object _fileLock = new();

    // AZ moves as (steps, arcmin moved) pairs, for the affine take-up + slope fit
    // (Alignment.AzMotionModel, 2026-09-28). A ratio cannot hold the take-up, so AZ stopped
    // writing CoeffSamplesAz then; that buffer is still read, as a fallback until AzMoves can
    // be fitted.
    public List<AzMoveSample> AzMoves           { get; set; } = new();
    public List<double> CoeffSamplesAz          { get; set; } = new();
    public List<double> CoeffSamplesAlt         { get; set; } = new();
    // ALT backlash is mechanical dead travel — a step quantity, not an angular one. One entry
    // per measured reversal: the TOTAL dead travel (firmware compensation + residual), 2026-09-10.
    public List<double> BacklashTotalStepsAlt   { get; set; } = new();

    // Direction of the last AZ push sent ("L"/"R") — by the loop or a manual move; null = never
    // recorded. Mechanical state rather than a learned value, so Reset Learning keeps it. HOME AZ
    // brings both screws to the peg but leaves the mount loaded this way, so a run's first push
    // the other way is a reversal though the firmware reports pushTouch=1 (2026-10-15, below).
    public string? LastAzDir { get; set; }

    // Superseded 2026-09-10. It mixed totals with post-compensation residuals, so its average
    // drifted down every time it was used (item 3). Still read — including by the settings.json
    // migration — only so AlignmentLoop can discard it once, with a log line.
    public List<double> BacklashStepSamplesAlt  { get; set; } = new();
    [JsonIgnore]
    public bool IsEmpty =>
        AzMoves.Count == 0 && CoeffSamplesAz.Count == 0 && CoeffSamplesAlt.Count == 0
        && BacklashTotalStepsAlt.Count == 0 && BacklashStepSamplesAlt.Count == 0;

    public void Clear()
    {
        AzMoves.Clear();
        CoeffSamplesAz.Clear();
        CoeffSamplesAlt.Clear();
        BacklashTotalStepsAlt.Clear();
        BacklashStepSamplesAlt.Clear();
    }

    /// <summary>Records an AZ push about to be sent; writes the file only when the direction changes.</summary>
    public void RecordAzPush(string dir)
    {
        if (LastAzDir == dir) return;
        LastAzDir = dir;
        Save();
    }

    /// <summary>True if calibration.json (or an uncommitted .tmp of it) exists at all — the
    /// signal that the one-time migration out of settings.json has already run.</summary>
    public static bool Exists => File.Exists(FilePath) || File.Exists(JsonFile.TmpOf(FilePath));

    public static CalibrationStore Load()
    {
        lock (_fileLock)
        {
            foreach (var (json, fromTmp) in ApaFiles.Store.ReadCandidates(FilePath))
            {
                CalibrationStore? store;
                try { store = JsonSerializer.Deserialize<CalibrationStore>(json); }
                catch { continue; }   // corrupt candidate — try the next one
                if (store is null) continue;

                if (fromTmp)
                {
                    ApaFiles.Store.Log($"Load() recovered calibration from {JsonFile.TmpOf(FilePath)} " +
                                 "(a previous Save()'s atomic rename had failed, leaving newer state stuck in .tmp)");
                    JsonFile.TryCommitTmp(FilePath);
                }
                return store;
            }
            return new CalibrationStore();
        }
    }

    /// <param name="allowClear">
    /// True only for an explicit "Reset Learning" (<see cref="Alignment.AlignmentLoop.ResetAll"/>).
    /// Any other caller trying to replace on-disk samples with empty buffers is refused and
    /// logged — that only ever happens through a bug, and it cost three sessions' worth of
    /// learned coefficients before the mid-deserialize Save was found (2026-08-31).
    /// </param>
    /// <returns>True if the file was committed; false if the write failed or was refused.</returns>
    public bool Save(bool allowClear = false)
    {
        lock (_fileLock)
        {
            if (!allowClear && IsEmpty && DiskHasSamples())
            {
                ApaFiles.Store.Log(
                    "Save() refused: in-memory calibration buffers are empty but calibration.json " +
                    "still holds samples — refusing to clobber learned coefficients. Only an " +
                    "explicit Reset Learning may clear them.");
                return false;
            }

            return ApaFiles.Store.TryWrite(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
    }

    /// <summary>True if the committed calibration.json holds samples worth protecting.</summary>
    private static bool DiskHasSamples()
    {
        try
        {
            if (!File.Exists(FilePath)) return false;
            var onDisk = JsonSerializer.Deserialize<CalibrationStore>(File.ReadAllText(FilePath));
            return onDisk is not null && !onDisk.IsEmpty;
        }
        catch { return false; }   // unreadable or corrupt — nothing there to protect
    }
}

/// <summary>One same-direction AZ move: the push steps commanded and the arcmin the mount moved
/// in the push direction (negative if the error grew).</summary>
public sealed record AzMoveSample(long Steps, double Moved);
