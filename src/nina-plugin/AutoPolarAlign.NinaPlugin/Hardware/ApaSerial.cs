using System.Collections.Concurrent;
using System.IO.Ports;

namespace AutoPolarAlign.NinaPlugin.Hardware;

public sealed class ApaSerial : IDisposable, IApaSerial
{
    public static ApaSerial? Current { get; private set; }

    private SerialPort? _port;
    private readonly ConcurrentQueue<string> _lineQueue = new();
    private readonly SemaphoreSlim _lineAvailable = new(0);
    private CancellationTokenSource? _readerCts;
    private bool _explicitDisconnect;

    /// <summary>Raised on the reader thread for every → command sent and ← line received.</summary>
    public event Action<string>? Logged;

    /// <summary>Raised on the reader thread when a screw makes contact with the rod ("L" or "R").</summary>
    public event Action<string>? TouchDetected;

    /// <summary>Raised on the reader thread when a screw loses contact with the rod ("L" or "R").</summary>
    public event Action<string>? TouchReleased;

    /// <summary>Raised on the reader thread when the port closes unexpectedly.</summary>
    public event Action? UnexpectedDisconnect;

    public bool IsConnected => _port?.IsOpen == true;

    // ── Port autodiscovery ────────────────────────────────────────────────────

    /// <summary>
    /// Opens <paramref name="comPort"/> briefly, sends IDENTIFY, and returns true if the
    /// firmware replies with "APA:…". The port is closed regardless of outcome.
    /// Safe to call in parallel across multiple ports.
    /// </summary>
    public static async Task<bool> ProbeAsync(string comPort, CancellationToken ct)
    {
        SerialPort? port = null;
        try
        {
            port = new SerialPort(comPort, 115200, Parity.None, 8, StopBits.One)
            {
                ReadTimeout  = 2000,
                WriteTimeout = 1000,
                NewLine      = "\r\n"
            };
            await Task.Run(() => port.Open(), ct);
            await Task.Delay(500, ct);                        // let device settle / drain boot noise
            try { if (port.BytesToRead > 0) port.ReadExisting(); } catch { }
            port.WriteLine("IDENTIFY");
            string reply = await Task.Run(() => port.ReadLine(), ct);
            return reply.TrimEnd().StartsWith("APA:", StringComparison.Ordinal);
        }
        catch { return false; }
        finally
        {
            try { port?.Close(); } catch { }
            port?.Dispose();
        }
    }

    // ── Connect / disconnect ──────────────────────────────────────────────────

    public async Task<bool> ConnectAsync(string comPort, CancellationToken ct = default)
    {
        _explicitDisconnect = true;
        Disconnect();
        _explicitDisconnect = false;

        _port = new SerialPort(comPort, 115200, Parity.None, 8, StopBits.One)
        {
            ReadTimeout  = 2000,
            WriteTimeout = 2000,
            NewLine      = "\r\n"
        };
        // Open on a thread-pool thread so the UI stays responsive.
        await Task.Run(() => _port.Open(), ct);

        _readerCts = new CancellationTokenSource();
        // ReadLoopAsync calls SerialPort.ReadLine() which is synchronous and blocks for up to
        // ReadTimeout ms on each call. Must run on a dedicated thread pool thread, never inline
        // on the UI thread (which would freeze NINA during every 2-second timeout cycle).
        _ = Task.Run(() => ReadLoopAsync(_readerCts.Token), _readerCts.Token);

        // Opening the port resets the Nano (DTR) and the bootloader runs for ~1–2 s before setup()
        // prints "APA:READY". The old fixed 500 ms wait was shorter than that, so the banner arrived
        // after the drain and was taken as the IDENTIFY reply (run logs: "→ IDENTIFY ← APA:READY") —
        // it only passed because both start with "APA:". Wait for the banner, then ask.
        await WaitForBootBannerAsync(TimeSpan.FromSeconds(3), ct);
        DrainQueue();

        // Apply a 10-second timeout so a non-responsive Arduino fails quickly.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var reply = await QueryAsync("IDENTIFY", timeout.Token);
        if (reply == "APA:READY") reply = await ReadLineAsync(timeout.Token);   // banner was later than 3 s after all
        bool ok = reply.StartsWith("APA:", StringComparison.Ordinal);
        FirmwareVersion = ok ? reply["APA:".Length..] : null;
        if (ok) Current = this;
        return ok;
    }

    /// <summary>Firmware version from IDENTIFY ("1.1"), or null when not connected.</summary>
    public string? FirmwareVersion { get; private set; }

    private async Task WaitForBootBannerAsync(TimeSpan max, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(max);
        try
        {
            while (await ReadLineAsync(wait.Token) != "APA:READY") { }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // No banner within the window: the board did not reset on open. IDENTIFY still decides.
        }
    }

    public void Disconnect()
    {
        _explicitDisconnect = true;
        if (Current == this) Current = null;
        _readerCts?.Cancel();
        _readerCts = null;
        try { _port?.Close(); } catch { }
        _port?.Dispose();
        _port = null;
        DrainQueue();
    }

    // ── Command helpers ───────────────────────────────────────────────────────

    /// <summary>Send command, wait for ACK then DONE:label.</summary>
    public async Task<string> MoveAsync(string command, CancellationToken ct)
    {
        WriteLine(command);
        await WaitForLineAsync("ACK", ct);
        var done = await WaitForPrefixAsync("DONE:", ct);
        return done["DONE:".Length..];
    }

    /// <summary>Send command, return first response line.</summary>
    public async Task<string> QueryAsync(string command, CancellationToken ct = default)
    {
        DrainQueue();
        WriteLine(command);
        return await ReadLineAsync(ct);
    }

    /// <summary>Send SET/RESET/STOP commands that reply with a single line (OK / ERROR).</summary>
    public async Task<string> SendAsync(string command, CancellationToken ct = default)
        => await QueryAsync(command, ct);

    public async Task WaitDoneAsync(CancellationToken ct)
        => await WaitForPrefixAsync("DONE:", ct);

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

    /// <inheritdoc/>
    public bool? LastAzPushWasTouching => (bool?)_lastAzPushWasTouching;

    /// <summary>
    /// MOVE AZ L|R &lt;steps&gt; — firmware approach-to-contact then push.
    /// Returns the logical AZ position reported at completion.
    /// Throws InvalidOperationException on ERROR:AZ:NOTOUCHED or ERROR:AZ:RETRACT_STUCK.
    /// </summary>
    public async Task<long> MoveAzAsync(string direction, long steps, CancellationToken ct)
    {
        _lastAzPushWasTouching = null;
        var done  = await MoveAsync($"MOVE AZ {direction} {steps}", ct);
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
        var done  = await MoveAsync($"MOVE ALT {direction} {steps}", ct);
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
        var done  = await MoveAsync("HOME AZ", ct);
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

    // ── Reader loop ───────────────────────────────────────────────────────────

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _port?.IsOpen == true)
            {
                string? line = null;
                try { line = _port.ReadLine()?.Trim(); }
                catch (TimeoutException) { continue; }
                catch { break; }

                if (!string.IsNullOrEmpty(line))
                {
                    Logged?.Invoke($"← {line}");
                    if (line.StartsWith("TOUCH ", StringComparison.Ordinal))
                    {
                        TouchDetected?.Invoke(line[6..]);   // "L" or "R"
                        continue;
                    }
                    if (line.StartsWith("RELEASE ", StringComparison.Ordinal))
                    {
                        TouchReleased?.Invoke(line[8..]);   // "L" or "R"
                        continue;
                    }
                    // Arrives before ACK; still queued below, where the waits skip over it.
                    if (line.StartsWith(AzStartPrefix, StringComparison.Ordinal))
                        _lastAzPushWasTouching = line.Contains("pushTouch=1", StringComparison.Ordinal);
                    _lineQueue.Enqueue(line);
                    _lineAvailable.Release();
                }
                await Task.Yield();
            }
        }
        catch (OperationCanceledException) { }

        if (!_explicitDisconnect && !ct.IsCancellationRequested)
        {
            if (Current == this) Current = null;
            _port?.Dispose();
            _port = null;
            UnexpectedDisconnect?.Invoke();
        }
    }

    /// <summary>
    /// Synchronous emergency stop — writes STOP then RELEASE directly to the serial port,
    /// bypassing the response queue. Safe to call from any thread.
    /// STOP halts all motors immediately; RELEASE disables all DRV8825 drivers (ENABLE pin HIGH).
    /// </summary>
    public void EmergencyStop()
    {
        try { _port?.WriteLine("STOP");    } catch { }
        try { _port?.WriteLine("RELEASE"); } catch { }
        Logged?.Invoke("→ STOP (emergency)");
        Logged?.Invoke("→ RELEASE (emergency)");
    }

    private void WriteLine(string cmd)
    {
        Logged?.Invoke($"→ {cmd}");
        _port?.WriteLine(cmd);
    }

    private async Task<string> ReadLineAsync(CancellationToken ct)
    {
        await _lineAvailable.WaitAsync(ct);
        _lineQueue.TryDequeue(out var line);
        return line ?? "";
    }

    private async Task WaitForLineAsync(string expected, CancellationToken ct)
    {
        while (true)
        {
            var line = await ReadLineAsync(ct);
            if (line == expected) return;
            if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                throw new InvalidOperationException($"Arduino: {line}");
        }
    }

    private async Task<string> WaitForPrefixAsync(string prefix, CancellationToken ct)
    {
        while (true)
        {
            var line = await ReadLineAsync(ct);
            if (line.StartsWith(prefix, StringComparison.Ordinal)) return line;
            if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                throw new InvalidOperationException($"Arduino: {line}");
        }
    }

    private void DrainQueue()
    {
        while (_lineQueue.TryDequeue(out _)) { }
        while (_lineAvailable.CurrentCount > 0) _lineAvailable.Wait(0);
    }

    public void Dispose() => Disconnect();
}
