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

    /// <summary>Test hook: if set, every motor move throws this instead of moving — simulates a hardware/driver fault mid-correction.</summary>
    public Exception? ThrowOnMove { get; set; }

    /// <summary>Test hook: if set, every motor move cancels this source before moving — simulates a user clicking Stop mid-correction.</summary>
    public CancellationTokenSource? CancelOnMove { get; set; }

    // ── IApaSerial ────────────────────────────────────────────────────────────

    public Task<(long Az, long Alt)> ReadPositionsAsync(CancellationToken ct = default)
        => Task.FromResult((AzPos, AltPos));

    public Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct)
    {
        BeforeMove();
        AzPos += direction == "L" ? +steps : -steps;
        AzOnlyMoves++;
        TotalMoves++;
        return Task.FromResult(AzPos);
    }

    public Task<long> MoveAltAsync(string direction, long steps, CancellationToken ct)
    {
        BeforeMove();
        AltPos += direction == "UP" ? +steps : -steps;
        AltOnlyMoves++;
        TotalMoves++;
        return Task.FromResult(AltPos);
    }

    public Task<(long azPos, long altPos)> MoveBothAsync(
        string azDir, long azSteps, string altDir, long altSteps, CancellationToken ct)
    {
        BeforeMove();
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
        return Task.FromResult((0L, 0L));
    }

    public Task<string> SendAsync(string command, CancellationToken ct = default)
    {
        SentCommands.Add(command);
        return Task.FromResult("OK");
    }
}
