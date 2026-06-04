using System.Collections.Generic;
using System.ComponentModel.Composition;
using Newtonsoft.Json;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Dockable;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using NINA.Core.Model;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Validations;

namespace AutoPolarAlign.NinaPlugin.Sequencer;

[Export(typeof(ISequenceItem))]
[ExportMetadata("Name",        "Auto Polar Align")]
[ExportMetadata("Description", "Run automated polar alignment via TPAA and motorized screws.")]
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
    }

    // Used by Clone() to carry mediator references to cloned instances.
    private AutoPolarAlignSequenceItem(AutoPolarAlignSequenceItem src)
        : this(src._camera!, src._telescope!) { }

    // ── Preset selection ──────────────────────────────────────────────────────

    private string _presetName = AutoPolarAlignVM.DefaultPresetName;

    [JsonProperty]
    public string PresetName
    {
        get => _presetName;
        set { _presetName = string.IsNullOrWhiteSpace(value) ? AutoPolarAlignVM.DefaultPresetName : value; RaisePropertyChanged(); }
    }

    public IReadOnlyList<string> AvailablePresets =>
    [
        AutoPolarAlignVM.DefaultPresetName,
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

        if (ApaSerial.Current?.IsConnected != true)
            issues.Add("APA device not connected — open the Auto Polar Align panel and connect.");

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
        var serial = ApaSerial.Current
            ?? throw new InvalidOperationException(
                "APA device not connected. Open the Auto Polar Align panel and connect first.");

        var settings = PluginSettings.Load();

        var effectivePreset = PresetName == AutoPolarAlignVM.DefaultPresetName ? null : PresetName;
        if (effectivePreset != null)
        {
            progress.Report(new ApplicationStatus { Status = $"Loading preset '{effectivePreset}'…" });
            var preset = PresetManager.Load(effectivePreset);
            if (preset != null) preset.ApplyTo(settings);
        }

        await using var tppa = new TppaWsClient(settings);
        await tppa.ConnectAsync(token);

        var loop = new AlignmentLoop(serial, tppa, settings);
        loop.StatusChanged      += s  => progress.Report(new ApplicationStatus { Status = s });
        loop.IterationCompleted += r  => progress.Report(new ApplicationStatus
            { Status = $"Iteration {r.Iteration}: {r.ErrorAfter:F2} arcmin  ×{r.ImprovementFactor:F1}" });
        loop.LoopCompleted += args =>
        {
            if (args.Reason == LoopStopReason.Error)
                throw new Exception($"AutoPolarAlign: {args.ErrorMessage}");
        };

        await loop.RunAsync(token);
    }

    // ── Clone ─────────────────────────────────────────────────────────────────

    public override object Clone()
    {
        var clone = new AutoPolarAlignSequenceItem(this) { PresetName = PresetName };
        clone.CopyMetaData(this);
        return clone;
    }
}
