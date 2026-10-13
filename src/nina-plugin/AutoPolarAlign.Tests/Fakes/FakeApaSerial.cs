using AutoPolarAlign.NinaPlugin.Hardware;

namespace AutoPolarAlign.Tests.Fakes;

/// <summary>
/// In-memory IApaSerial that tracks logical positions identically to the firmware:
///   AZ  — L = +steps, R = −steps
///   ALT — UP = +steps, DOWN = −steps
/// </summary>
public sealed class FakeApaSerial : IApaSerial
{
    public long AzPos  { get; private set; }
    public long AltPos { get; private set; }

    public int TotalMoves    { get; private set; }
    public int AzOnlyMoves   { get; private set; }
    public int AltOnlyMoves  { get; private set; }
    public int BothMoves     { get; private set; }
    public int HomeAzCalls   { get; private set; }

    public List<string> SentCommands { get; } = new();

    /// <summary>Every motor move in order, e.g. "ALT UP 1", "AZ L 500", "AZ L 500 ALT DOWN 300".</summary>
    public List<string> MoveLog { get; } = new();

    /// <summary>Firmware SET BACKLASH Z value: answered by GET BACKLASH, updated by SET BACKLASH Z.</summary>
    public long BacklashZ { get; set; }

    /// <summary>
    /// The ALT direction the firmware remembers ("UP"/"DOWN"/null = none), reported as ALTDIR by
    /// GET BACKLASH and updated by every ALT move — as firmware 1.1 keeps it in EEPROM.
    /// </summary>
    public string? AltDir { get; set; }

    /// <summary>False simulates firmware 1.0, whose GET BACKLASH has no ZDIR / ALTDIR.</summary>
    public bool ReportsAltDir { get; set; } = true;

    /// <summary>Test hook: if set, every motor move throws this instead of moving — simulates a hardware/driver fault mid-correction.</summary>
    public Exception? ThrowOnMove { get; set; }

    /// <summary>Test hook: if set, every motor move cancels this source before moving — simulates a user clicking Stop mid-correction.</summary>
    public CancellationTokenSource? CancelOnMove { get; set; }

    /// <summary>
    /// Mirrors the firmware: the push screw is already on the rod unless the last AZ move went
    /// the other way. HOME AZ puts both screws on the rod, so after it nothing is a reversal.
    /// </summary>
    public bool? LastAzPushWasTouching { get; private set; }

    /// <summary>Firmware 1.1 reports none of it; tests that need a trace set one.</summary>
    public AzMoveTrace LastAzTrace { get; set; } = AzMoveTrace.None;
    private string? _lastAzDir;

    /// <summary>
    /// Test hook: both screws sit on the rod, so the firmware reports pushTouch=1 even on a
    /// reversal (2026-10-07: contact sensors fluttering through the TPPA restart).
    /// </summary>
    public bool BothScrewsOnRod { get; set; }

    private void TrackAz(string dir)
    {
        LastAzPushWasTouching = BothScrewsOnRod || _lastAzDir is null || _lastAzDir == dir;
        _lastAzDir = dir;
    }

    // ── IApaSerial ────────────────────────────────────────────────────────────

    public Task<(long Az, long Alt)> ReadPositionsAsync(CancellationToken ct = default)
        => Task.FromResult((AzPos, AltPos));

    public Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct)
    {
        BeforeMove();
        MoveLog.Add($"AZ {direction} {steps}");
        TrackAz(direction);
        AzPos += direction == "L" ? +steps : -steps;
        AzOnlyMoves++;
        TotalMoves++;
        return Task.FromResult(AzPos);
    }

    public Task<long> MoveAltAsync(string direction, long steps, CancellationToken ct)
    {
        BeforeMove();
        MoveLog.Add($"ALT {direction} {steps}");
        if (steps > 0) AltDir = direction;
        AltPos += direction == "UP" ? +steps : -steps;
        AltOnlyMoves++;
        TotalMoves++;
        return Task.FromResult(AltPos);
    }

    public Task<(long azPos, long altPos)> MoveBothAsync(
        string azDir, long azSteps, string altDir, long altSteps, CancellationToken ct)
    {
        BeforeMove();
        MoveLog.Add($"AZ {azDir} {azSteps} ALT {altDir} {altSteps}");
        TrackAz(azDir);
        if (altSteps > 0) AltDir = altDir;
        AzPos  += azDir  == "L"  ? +azSteps  : -azSteps;
        AltPos += altDir == "UP" ? +altSteps : -altSteps;
        BothMoves++;
        TotalMoves++;
        return Task.FromResult((AzPos, AltPos));
    }

    private void BeforeMove()
    {
        CancelOnMove?.Cancel();
        if (ThrowOnMove is not null) throw ThrowOnMove;
    }

    public Task<(long x, long y)> HomeAzAsync(CancellationToken ct)
    {
        HomeAzCalls++;
        _lastAzDir = null;
        return Task.FromResult((0L, 0L));
    }

    public Task<string> SendAsync(string command, CancellationToken ct = default)
    {
        SentCommands.Add(command);
        if (command == "GET BACKLASH")
            return Task.FromResult(ReportsAltDir
                ? $"X:0|Y:0|Z:{BacklashZ}|ZDIR:{AltDir switch { "UP" => "+1", "DOWN" => "-1", _ => "0" }}|ALTDIR:{AltDir ?? "NONE"}"
                : $"X:0|Y:0|Z:{BacklashZ}");
        if (command.StartsWith("SET BACKLASH Z ", StringComparison.Ordinal))
            BacklashZ = long.Parse(command["SET BACKLASH Z ".Length..]);
        return Task.FromResult("OK");
    }
}
