namespace AutoPolarAlign.NinaPlugin.Hardware;

/// <summary>
/// Abstraction over the Arduino serial protocol.
/// Enables unit testing of AlignmentLoop and TpaaSimulator without a real serial port.
/// </summary>
public interface IApaSerial
{
    /// <summary>Returns logical (AZ, ALT) positions — approach and backlash excluded.</summary>
    Task<(long Az, long Alt)> ReadPositionsAsync(CancellationToken ct = default);

    /// <summary>MOVE AZ L|R — approach-to-contact + push. Returns logical AZ position.</summary>
    Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct);

    /// <summary>MOVE ALT UP|DOWN — backlash-compensated. Returns logical ALT position.</summary>
    Task<long> MoveAltAsync(string direction, long steps, CancellationToken ct);

    /// <summary>MOVE AZ … ALT … — simultaneous compound command.</summary>
    Task<(long azPos, long altPos)> MoveBothAsync(
        string azDir, long azSteps, string altDir, long altSteps, CancellationToken ct);

    /// <summary>SEEK X|Y — drive to rod contact. Returns stepper position at touch.</summary>
    Task<long> SeekAsync(string axis, int maxSteps, CancellationToken ct);

    /// <summary>Send a single-line command and return the firmware's response line.</summary>
    Task<string> SendAsync(string command, CancellationToken ct = default);
}
