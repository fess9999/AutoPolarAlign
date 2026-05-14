using System.ComponentModel.Composition;
using System.Runtime.CompilerServices;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tpaa;
using NINA.Core.Model;
using NINA.Sequencer.SequenceItem;

namespace AutoPolarAlign.NinaPlugin.Sequencer;

[Export(typeof(ISequenceItem))]
[ExportMetadata("Name",        "Auto Polar Align")]
[ExportMetadata("Description", "Run automated polar alignment via TPAA and motorized screws.")]
[ExportMetadata("Icon",        "RotateLeftSVG")]
[ExportMetadata("Category",    "Telescope")]
public sealed class AutoPolarAlignSequenceItem : SequenceItem
{
    private readonly PluginSettings _defaults = PluginSettings.Load();

    // ── Per-step overrides (shown in sequence editor) ─────────────────────────
    private double _toleranceArcmin;
    public double ToleranceArcmin
    {
        get => _toleranceArcmin;
        set { _toleranceArcmin = value; RaisePropertyChanged(); }
    }

    private int _maxIterations;
    public int MaxIterations
    {
        get => _maxIterations;
        set { _maxIterations = value; RaisePropertyChanged(); }
    }

    public AutoPolarAlignSequenceItem()
    {
        // Seed from plugin-wide defaults so sequences get sensible values immediately.
        _toleranceArcmin = _defaults.ToleranceArcmin;
        _maxIterations   = _defaults.MaxIterations;
    }

    // ── Execution ─────────────────────────────────────────────────────────────
    public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        var serial = ApaSerial.Current
            ?? throw new InvalidOperationException(
                "AutoPolarAlign: Arduino not connected. Open the Auto Polar Align panel and connect first.");

        // Build a settings overlay that respects per-step overrides.
        var settings = PluginSettings.Load();
        settings.ToleranceArcmin = ToleranceArcmin;
        settings.MaxIterations   = MaxIterations;

        await using var tpaa = new TpaaWsClient(settings);
        await tpaa.ConnectAsync(token);

        var cfg    = await serial.QueryAsync("GET CONFIG", token);
        int azMapX = ParseAzMapX(cfg);

        var loop = new AlignmentLoop(serial, tpaa, settings) { AzMapX = azMapX };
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

    // ── Clone (sequencer requires this) ───────────────────────────────────────
    public override object Clone() => new AutoPolarAlignSequenceItem
    {
        ToleranceArcmin = ToleranceArcmin,
        MaxIterations   = MaxIterations
    };

    // ── Helpers ───────────────────────────────────────────────────────────────
    private static int ParseAzMapX(string config)
    {
        var idx = config.IndexOf("AZ_MAP:", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return 1;
        return config[(idx + 7)..].TrimStart().StartsWith("-") ? -1 : 1;
    }
}
