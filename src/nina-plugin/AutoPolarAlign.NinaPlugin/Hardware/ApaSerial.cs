using AstroCore.Serial;

namespace AutoPolarAlign.NinaPlugin.Hardware;

/// <summary>
/// The APA firmware's serial protocol on top of AstroCore's <see cref="LineSerialPort"/>,
/// which owns the port, the IDENTIFY handshake, the reply queue and the reader thread.
/// TOUCH/RELEASE contact events arrive unsolicited and are routed to <see cref="TouchDetected"/>
/// and <see cref="TouchReleased"/>, never into the reply queue.
/// </summary>
public sealed class ApaSerial : LineSerialPort, IApaSerial
{
    /// <summary>Raised on the reader thread when a screw makes contact with the rod ("L" or "R").</summary>
    public event Action<string>? TouchDetected;

    /// <summary>Raised on the reader thread when a screw loses contact with the rod ("L" or "R").</summary>
    public event Action<string>? TouchReleased;

    public ApaSerial() : base("APA")
    {
        IsUnsolicited = line => line.StartsWith("TOUCH ", StringComparison.Ordinal)
                             || line.StartsWith("RELEASE ", StringComparison.Ordinal);
        UnsolicitedLine += line =>
        {
            var side = TouchSide(line);
            if (line.StartsWith("TOUCH ", StringComparison.Ordinal)) TouchDetected?.Invoke(side);
            else                                                     TouchReleased?.Invoke(side);
        };
    }

    /// <summary>
    /// Opens <paramref name="comPort"/> briefly, sends IDENTIFY, and returns true if the
    /// firmware replies with "APA:…". Safe to call in parallel across multiple ports.
    /// </summary>
    public static Task<bool> ProbeAsync(string comPort, CancellationToken ct)
        => ProbeAsync(comPort, "APA", ct);

    // ── Command helpers ───────────────────────────────────────────────────────

    /// <summary>Send command, wait for ACK then DONE:label.</summary>
    public Task<string> MoveAsync(string command, CancellationToken ct)
        => CommandWithDoneAsync(command, ct);

    /// <summary>Send SET/RESET/STOP commands that reply with a single line (OK / ERROR).</summary>
    public Task<string> SendAsync(string command, CancellationToken ct = default)
        => QueryAsync(command, ct);

    public Task WaitDoneAsync(CancellationToken ct)
        => WaitForPrefixAsync("DONE:", ct);

    /// <summary>
    /// Returns the firmware's logical axis positions: AZ (push-steps only, approach excluded)
    /// and ALT (Z stepper position with backlash overshoot already zeroed).
    /// </summary>
    public async Task<(long Az, long Alt)> ReadPositionsAsync(CancellationToken ct = default)
    {
        var resp = await QueryAsync("GET POS", ct);
        long az = 0, alt = 0;
        foreach (var part in resp.Split('|'))
        {
            var kv = part.Split(':');
            if (kv.Length < 2) continue;
            switch (kv[0].Trim())
            {
                case "AZ":  long.TryParse(kv[1], out az);  break;
                case "ALT": long.TryParse(kv[1], out alt); break;
            }
        }
        return (az, alt);
    }

    private const string AzStartPrefix = "DBG:AZ:START:";
    private volatile object? _lastAzPushWasTouching;   // boxed bool — volatile needs a reference type
    private volatile AzMoveTrace _lastAzTrace = AzMoveTrace.None;

    /// <inheritdoc/>
    public bool? LastAzPushWasTouching => (bool?)_lastAzPushWasTouching;

    /// <inheritdoc/>
    public AzMoveTrace LastAzTrace => _lastAzTrace;

    /// <summary>
    /// MOVE AZ L|R &lt;steps&gt; — firmware approach-to-contact then push.
    /// Returns the logical AZ position reported at completion.
    /// Throws InvalidOperationException on ERROR:AZ:NOTOUCHED or ERROR:AZ:RETRACT_STUCK.
    /// </summary>
    public async Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct)
    {
        _lastAzPushWasTouching = null;
        _lastAzTrace           = AzMoveTrace.None;
        var done  = await CommandWithDoneAsync($"MOVE AZ {direction} {steps}", ct);
        // done = "AZ:L:1234"  (DONE: prefix already stripped by MoveAsync)
        var parts = done.Split(':');
        return parts.Length >= 3 && long.TryParse(parts[2], out var pos) ? pos : 0;
    }

    /// <summary>
    /// MOVE ALT UP|DOWN &lt;steps&gt; — backlash-compensated altitude correction.
    /// Returns the Z stepper position reported at completion.
    /// </summary>
    public async Task<long> MoveAltAsync(string direction, long steps, CancellationToken ct)
    {
        var done  = await CommandWithDoneAsync($"MOVE ALT {direction} {steps}", ct);
        // done = "ALT:UP:567"
        var parts = done.Split(':');
        return parts.Length >= 3 && long.TryParse(parts[2], out var pos) ? pos : 0;
    }

    /// <summary>
    /// HOME AZ — drives both AZ screws to rod contact simultaneously.
    /// Returns (x, y) stepper positions at contact.
    /// Throws InvalidOperationException if contact is never made (ERROR:HOME:AZ:NOTOUCHED).
    /// </summary>
    public async Task<(long x, long y)> HomeAzAsync(CancellationToken ct)
    {
        var done  = await CommandWithDoneAsync("HOME AZ", ct);
        // done = "HOME:AZ:X:1234:Y:5678"  (DONE: prefix already stripped by MoveAsync)
        var parts = done.Split(':');
        long x = 0, y = 0;
        if (parts.Length >= 6)
        {
            long.TryParse(parts[3], out x);
            long.TryParse(parts[5], out y);
        }
        return (x, y);
    }

    /// <summary>
    /// MOVE AZ L|R &lt;azSteps&gt; ALT UP|DOWN &lt;altSteps&gt; — compound simultaneous command.
    /// Firmware fires one ACK then two independent DONE: lines (ALT first, then AZ) in any order.
    /// Returns (azPos, altPos) — the logical positions at completion.
    /// Throws InvalidOperationException if contact is never made (ERROR:AZ:NOTOUCHED).
    /// </summary>
    public async Task<(long azPos, long altPos)> MoveBothAsync(
        string azDir, long azSteps, string altDir, long altSteps, CancellationToken ct)
    {
        _lastAzPushWasTouching = null;
        _lastAzTrace           = AzMoveTrace.None;
        WriteLine($"MOVE AZ {azDir} {azSteps} ALT {altDir} {altSteps}");
        await WaitForLineAsync("ACK", ct);

        // Collect exactly two DONE: responses — order is non-deterministic
        // (ALT tends to finish first; AZ always last because of the approach phase).
        long azPos = 0, altPos = 0;
        for (int i = 0; i < 2; i++)
        {
            var done  = await WaitForPrefixAsync("DONE:", ct);
            var body  = done["DONE:".Length..];   // e.g. "AZ:L:1234" or "ALT:UP:567"
            var parts = body.Split(':');
            if (parts.Length >= 3)
            {
                if (parts[0] == "AZ")
                    long.TryParse(parts[2], out azPos);
                else if (parts[0] == "ALT")
                    long.TryParse(parts[2], out altPos);
            }
        }
        return (azPos, altPos);
    }

    // Arrives before ACK; still queued, where the waits skip over it.
    protected override void OnLineReceived(string line)
    {
        if (line.StartsWith(AzStartPrefix, StringComparison.Ordinal))
        {
            _lastAzPushWasTouching = line.Contains("pushTouch=1", StringComparison.Ordinal);
            _lastAzTrace = _lastAzTrace with { StartX = Field(line, "X="), StartY = Field(line, "Y=") };
        }
        else if (line.StartsWith("DBG:AZ:CLEAR:", StringComparison.Ordinal))
            _lastAzTrace = _lastAzTrace with { ClearSteps = Field(line, "steps=") };
        else if (line.StartsWith("DBG:AZ:CONTACT:", StringComparison.Ordinal))
            _lastAzTrace = _lastAzTrace with { ContactSteps = Field(line, "steps=") };
        else if (line.StartsWith("DBG:AZ:END:", StringComparison.Ordinal))
            _lastAzTrace = _lastAzTrace with { EndX = Field(line, "X="), EndY = Field(line, "Y=") };
    }

    /// <summary>"L" or "R" from "TOUCH L" (1.1) or "TOUCH L X:-123 Y:456" (1.2) — the second token.</summary>
    public static string TouchSide(string line) => line.Split(' ')[1];

    /// <summary>The integer after <paramref name="key"/> in a <c>DBG:…</c> line, e.g. "X=-123" → −123.</summary>
    public static long? Field(string line, string key)
    {
        int i = line.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return null;
        i += key.Length;
        int j = i;
        if (j < line.Length && line[j] == '-') j++;
        while (j < line.Length && char.IsDigit(line[j])) j++;
        return long.TryParse(line.AsSpan(i, j - i), out var v) ? v : null;
    }

    /// <summary>
    /// Synchronous emergency stop — writes STOP then RELEASE directly to the serial port,
    /// bypassing the response queue. Safe to call from any thread.
    /// STOP halts all motors immediately; RELEASE disables all DRV8825 drivers (ENABLE pin HIGH).
    /// </summary>
    public void EmergencyStop()
    {
        WriteRaw("STOP");
        WriteRaw("RELEASE");
    }
}
