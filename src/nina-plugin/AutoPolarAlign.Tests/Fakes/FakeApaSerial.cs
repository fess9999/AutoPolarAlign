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

    // ── IApaSerial ────────────────────────────────────────────────────────────

    public Task<(long Az, long Alt)> ReadPositionsAsync(CancellationToken ct = default)
        => Task.FromResult((AzPos, AltPos));

    public Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct)
    {
        AzPos += direction == "L" ? +steps : -steps;
        AzOnlyMoves++;
        TotalMoves++;
        return Task.FromResult(AzPos);
    }

    public Task<long> MoveAltAsync(string direction, long steps, CancellationToken ct)
    {
        AltPos += direction == "UP" ? +steps : -steps;
        AltOnlyMoves++;
        TotalMoves++;
        return Task.FromResult(AltPos);
    }

    public Task<(long azPos, long altPos)> MoveBothAsync(
        string azDir, long azSteps, string altDir, long altSteps, CancellationToken ct)
    {
        AzPos  += azDir  == "L"  ? +azSteps  : -azSteps;
        AltPos += altDir == "UP" ? +altSteps : -altSteps;
        BothMoves++;
        TotalMoves++;
        return Task.FromResult((AzPos, AltPos));
    }

    public Task<long> SeekAsync(string axis, int maxSteps, CancellationToken ct)
        => Task.FromResult(0L);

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
