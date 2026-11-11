namespace AutoPolarAlign.NinaPlugin.Hardware;

/// <summary>
/// Abstraction over the Arduino serial protocol.
/// Enables unit testing of AlignmentLoop without a real serial port.
/// </summary>
public interface IApaSerial
{
    /// <summary>Returns logical (AZ, ALT) positions — approach and backlash excluded.</summary>
    Task<(long Az, long Alt)> ReadPositionsAsync(CancellationToken ct = default);

    /// <summary>MOVE AZ L|R — approach-to-contact + push. Returns logical AZ position.</summary>
    Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct);

    /// <summary>
    /// Whether the push screw was already on the peg when the last <c>MOVE AZ</c> started
    /// (firmware <c>DBG:AZ:START:pushTouch=</c>). False means it had to approach first — a
    /// direction reversal. Null if the firmware did not report it.
    /// </summary>
    bool? LastAzPushWasTouching { get; }

    /// <summary>
    /// What firmware 1.2+ reported about the last <c>MOVE AZ</c> beyond the logical push count —
    /// see <see cref="AzMoveTrace"/>. <see cref="AzMoveTrace.None"/> on firmware 1.1.
    /// </summary>
    AzMoveTrace LastAzTrace { get; }

    /// <summary>MOVE ALT UP|DOWN — backlash-compensated. Returns logical ALT position.</summary>
    Task<long> MoveAltAsync(string direction, long steps, CancellationToken ct);

    /// <summary>MOVE AZ … ALT … — simultaneous compound command.</summary>
    Task<(long azPos, long altPos)> MoveBothAsync(
        string azDir, long azSteps, string altDir, long altSteps, CancellationToken ct);

    /// <summary>
    /// HOME AZ — drives both AZ screws to peg contact simultaneously using
    /// max_approach_steps as travel limit (same guardrail as MOVE AZ).
    /// Returns (x, y) stepper positions at contact.
    /// Throws InvalidOperationException if either screw fails to contact (ERROR:HOME:AZ:NOTOUCHED).
    /// </summary>
    Task<(long x, long y)> HomeAzAsync(CancellationToken ct);

    /// <summary>Send a single-line command and return the firmware's response line.</summary>
    Task<string> SendAsync(string command, CancellationToken ct = default);
}

/// <summary>
/// The parts of a <c>MOVE AZ</c> the logical step count leaves out (firmware 1.2+): how far the
/// retract screw backed off before its contact released (<c>DBG:AZ:CLEAR</c>), how far the push
/// screw travelled to reach the peg (<c>DBG:AZ:CONTACT</c>, 0 when it was already touching), and both
/// screw positions at the start and end. Null = not reported — firmware 1.1, or the phase did not
/// happen (no CLEAR when the retract screw was not touching).
/// </summary>
public sealed record AzMoveTrace(
    long? ClearSteps, long? ContactSteps, long? StartX, long? StartY, long? EndX, long? EndY)
{
    public static readonly AzMoveTrace None = new(null, null, null, null, null, null);

    public string Describe()
    {
        static string F(long? v) => v?.ToString() ?? "-";
        return $"clear {F(ClearSteps)}  contact {F(ContactSteps)}  X {F(StartX)}→{F(EndX)}  Y {F(StartY)}→{F(EndY)}";
    }
}
