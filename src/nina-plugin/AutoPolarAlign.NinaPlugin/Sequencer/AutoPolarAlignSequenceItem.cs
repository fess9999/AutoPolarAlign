using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Windows;
using AstroCore.Serial;
using Newtonsoft.Json;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Validations;

namespace AutoPolarAlign.NinaPlugin.Sequencer;

[Export(typeof(ISequenceItem))]
[ExportMetadata("Name",        "Auto Polar Align")]
[ExportMetadata("Description", "Run automated polar alignment via TPPA and motorized screws.")]
[ExportMetadata("Icon",        Plugin.IconKey)]
[ExportMetadata("Category",    "Telescope")]
[JsonObject(MemberSerialization.OptIn)]
public sealed class AutoPolarAlignSequenceItem : SequenceItem, IValidatable
{
    private readonly ICameraMediator?    _camera;
    private readonly ITelescopeMediator? _telescope;

    // ── Constructors ──────────────────────────────────────────────────────────

    [ImportingConstructor]
    public AutoPolarAlignSequenceItem(ICameraMediator camera, ITelescopeMediator telescope)
    {
        _camera    = camera;
        _telescope = telescope;

        // Re-validate when the controller connects or drops, so the block's exclamation mark
        // follows the link instead of waiting for the next sequence edit. Weak: NINA creates and
        // discards many item instances (templates, clones), and the connection lives for the
        // whole NINA session. SerialConnection raises it on the UI thread.
        WeakEventManager<SerialConnection, EventArgs>.AddHandler(
            ApaConnection.Instance.Connection, nameof(SerialConnection.StateChanged), (_, _) => Validate());
    }

    // Used by Clone() to carry mediator references to cloned instances.
    private AutoPolarAlignSequenceItem(AutoPolarAlignSequenceItem src)
        : this(src._camera!, src._telescope!) { }

    // ── Preset selection ──────────────────────────────────────────────────────

    private string _presetName = PresetsController.DefaultPresetName;

    [JsonProperty]
    public string PresetName
    {
        get => _presetName;
        set { _presetName = string.IsNullOrWhiteSpace(value) ? PresetsController.DefaultPresetName : value; RaisePropertyChanged(); }
    }

    public IReadOnlyList<string> AvailablePresets =>
    [
        PresetsController.DefaultPresetName,
        .. PresetManager.GetNames(),
    ];

    // ── Validation ────────────────────────────────────────────────────────────

    private IList<string> _issues = [];
    public IList<string> Issues
    {
        get => _issues;
        private set { _issues = value; RaisePropertyChanged(); }
    }

    public bool Validate()
    {
        var issues = new List<string>();

        var link = ApaConnection.Instance.Connection;
        if (!link.IsConnected)
            issues.Add($"AutoPolarAlign controller not connected ({link.Status}). " +
                       "Port and Connect: Options → Plugins → AutoPolarAlign.");

        if (_camera?.GetInfo().Connected != true)
            issues.Add("Camera not connected.");

        if (_telescope?.GetInfo().Connected != true)
            issues.Add("Telescope not connected.");

        bool tppaLoaded = AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.GetName().Name?.Contains("PolarAlignment") == true);
        if (!tppaLoaded)
            issues.Add("Three Point Polar Alignment plugin not found — install it from the NINA plugin store.");

        bool advApiLoaded = AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.GetName().Name == "ninaAPI");
        if (!advApiLoaded)
            issues.Add("Advanced API plugin (ninaAPI) not found — install it from the NINA plugin store.");

        Issues = issues;
        return issues.Count == 0;
    }

    // ── Execution ─────────────────────────────────────────────────────────────

    public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        var link = ApaConnection.Instance.Connection;
        var serial = link.IsConnected ? ApaConnection.Instance.Serial
            : throw new InvalidOperationException(
                $"AutoPolarAlign controller not connected ({link.Status}). " +
                "Port and Connect: Options → Plugins → AutoPolarAlign.");

        var settings = PluginSettings.Instance;

        var effectivePreset = PresetName == PresetsController.DefaultPresetName ? null : PresetName;
        if (effectivePreset != null)
        {
            progress.Report(new ApplicationStatus { Status = $"Loading preset '{effectivePreset}'…" });
            var preset = PresetManager.Load(effectivePreset)
                ?? throw new InvalidOperationException(
                    $"Preset '{effectivePreset}' not found on disk. Check the Auto Polar Align panel's preset list.");
            preset.ApplyTo(settings);
        }

        // The sequencer path has no session log (that is the dock panel's), so its record of an
        // unattended run goes to NINA's own log.
        static void Log(string s) => Logger.Info($"AutoPolarAlign: {s}");
        Log($"Sequencer run, preset '{PresetName}'.");

        await using var tppa = new TppaWsClient(settings);
        tppa.LogMessage += Log;

        // Stopping the sequence (or skipping this item) cancels the token. The dock panel's Stop
        // halts the motors at once; do the same here rather than letting a push run on.
        using var stopMotors = token.Register(() =>
        {
            Log("Cancelled: STOP + RELEASE sent to the controller.");
            serial.EmergencyStop();
        });

        await SequenceRun.RunAsync(serial, tppa, settings,
            s => progress.Report(new ApplicationStatus { Status = s }), Log, token);
    }

    // ── Clone ─────────────────────────────────────────────────────────────────

    public override object Clone()
    {
        var clone = new AutoPolarAlignSequenceItem(this) { PresetName = PresetName };
        clone.CopyMetaData(this);
        return clone;
    }
}
