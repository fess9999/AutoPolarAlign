using System.ComponentModel.Composition;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Dockable;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using NINA.Core.Model;
using NINA.Sequencer.SequenceItem;

namespace AutoPolarAlign.NinaPlugin.Sequencer;

[Export(typeof(ISequenceItem))]
[ExportMetadata("Name",        "Auto Polar Align")]
[ExportMetadata("Description", "Run automated polar alignment via TPAA and motorized screws.")]
[ExportMetadata("Icon",        Plugin.IconKey)]
[ExportMetadata("Category",    "Telescope")]
[JsonObject(MemberSerialization.OptIn)]
public sealed class AutoPolarAlignSequenceItem : SequenceItem
{
    // ── Preset selection ──────────────────────────────────────────────────────
    // Empty / "(Default)" → run with current settings.json as-is.
    // Any other value → load that preset from disk before running.

    private string _presetName = AutoPolarAlignVM.DefaultPresetName;

    [JsonProperty]
    public string PresetName
    {
        get => _presetName;
        set { _presetName = string.IsNullOrWhiteSpace(value) ? AutoPolarAlignVM.DefaultPresetName : value; RaisePropertyChanged(); }
    }

    // Drives the preset ComboBox in the view — read fresh from disk each time.
    public IReadOnlyList<string> AvailablePresets =>
    [
        AutoPolarAlignVM.DefaultPresetName,
        .. PresetManager.GetNames(),
    ];

    public AutoPolarAlignSequenceItem() { }

    // ── Execution ─────────────────────────────────────────────────────────────
    public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        var serial = ApaSerial.Current
            ?? throw new InvalidOperationException(
                "AutoPolarAlign: Arduino not connected. Open the Auto Polar Align panel and connect first.");

        var settings = PluginSettings.Load();

        var effectivePreset = string.IsNullOrWhiteSpace(PresetName) || PresetName == AutoPolarAlignVM.DefaultPresetName
            ? null
            : PresetName;

        if (effectivePreset != null)
        {
            progress.Report(new ApplicationStatus { Status = $"Loading preset '{effectivePreset}'…" });
            var preset = PresetManager.Load(effectivePreset);
            if (preset != null)
                preset.ApplyTo(settings);
        }

        await using var tppa = new TppaWsClient(settings);
        await tppa.ConnectAsync(token);

        var loop = new AlignmentLoop(serial, tppa, settings);
        loop.StatusChanged      += s  => progress.Report(new ApplicationStatus { Status = s });
        loop.IterationCompleted += r  => progress.Report(new ApplicationStatus
        {
            Status = $"Iteration {r.Iteration}: {r.ErrorAfter:F2} arcmin  ×{r.ImprovementFactor:F1}"
        });
        loop.LoopCompleted += args =>
        {
            if (args.Reason == LoopStopReason.Error)
                throw new Exception($"AutoPolarAlign: {args.ErrorMessage}");
        };

        await loop.RunAsync(token);
    }

    // ── Clone ─────────────────────────────────────────────────────────────────
    public override object Clone() => new AutoPolarAlignSequenceItem
    {
        PresetName = PresetName,
    };
}
