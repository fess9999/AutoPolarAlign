using System.Collections.Concurrent;
using System.IO.Ports;

namespace AutoPolarAlign.NinaPlugin.Hardware;

/// <summary>
/// Serial port wrapper for the AutoPolarAlign Arduino.
/// Command pattern: send command → receive ACK → receive DONE:label
/// Query commands (IDENTIFY, GET *) respond synchronously with a single line.
/// </summary>
public sealed class ApaSerial : IDisposable
{
    // Shared connection — dockable VM sets this; sequence item reads it.
    public static ApaSerial? Current { get; private set; }

    private SerialPort? _port;
    private readonly ConcurrentQueue<string> _lineQueue = new();
    private readonly SemaphoreSlim _lineAvailable = new(0);
    private CancellationTokenSource? _readerCts;

    public bool IsConnected => _port?.IsOpen == true;

    // ── Connect / disconnect ──────────────────────────────────────────────────

    public async Task<bool> ConnectAsync(string comPort, CancellationToken ct = default)
    {
        Disconnect();
        _port = new SerialPort(comPort, 115200, Parity.None, 8, StopBits.One)
        {
            ReadTimeout  = 2000,
            WriteTimeout = 2000,
            NewLine      = "\r\n"
        };
        _port.Open();

        _readerCts = new CancellationTokenSource();
        _ = ReadLoopAsync(_readerCts.Token);

        // Flush any startup noise, then identify
        await Task.Delay(200, ct);
        DrainQueue();

        var reply = await QueryAsync("IDENTIFY", ct);
        bool ok = reply.StartsWith("APA:", StringComparison.Ordinal);
        if (ok) Current = this;
        return ok;
    }

    public void Disconnect()
    {
        if (Current == this) Current = null;
        _readerCts?.Cancel();
        _readerCts = null;
        try { _port?.Close(); } catch { }
        _port?.Dispose();
        _port = null;
        DrainQueue();
    }

    // ── Command helpers ───────────────────────────────────────────────────────

    /// <summary>Send command, wait for ACK then DONE:label. Returns the label after colon.</summary>
    public async Task<string> MoveAsync(string command, CancellationToken ct)
    {
        WriteLine(command);
        await WaitForLineAsync("ACK", ct);
        var done = await WaitForPrefixAsync("DONE:", ct);
        return done["DONE:".Length..];
    }

    /// <summary>Send command, wait for the first response line.</summary>
    public async Task<string> QueryAsync(string command, CancellationToken ct = default)
    {
        DrainQueue();
        WriteLine(command);
        return await ReadLineAsync(ct);
    }

    /// <summary>Send any raw command, return first response line (OK, ACK, value, etc.).</summary>
    public async Task<string> SendRawAsync(string command, CancellationToken ct = default)
        => await QueryAsync(command, ct);

    /// <summary>Waits for DONE after an already-sent motion command (e.g. pre-retract JOG).</summary>
    public async Task WaitDoneAsync(CancellationToken ct)
        => await WaitForPrefixAsync("DONE:", ct);

    // ── AZ/ALT move with safety retract ──────────────────────────────────────

    /// <summary>
    /// Move AZ by azSteps and ALT by altSteps simultaneously, with a safety
    /// pre-retract of the opposing AZ motor before each AZ correction.
    /// azMapX / azMapY must be +1 or -1 (read from GET CONFIG on connect).
    /// </summary>
    public async Task MoveWithSafetyAsync(long azSteps, long altSteps,
        int azMapX, int safetyRetractSteps, CancellationToken ct)
    {
        if (azSteps != 0 && safetyRetractSteps > 0)
        {
            // Determine which motor retracts: for positive AZ, az_map_x=+1 means X pushes → retract Y
            // For negative AZ, X retracts → retract X first.
            // "Retract" always = negative steps on that motor (physical retraction convention).
            string retractCmd = (azSteps > 0 && azMapX > 0) || (azSteps < 0 && azMapX < 0)
                ? $"JOG Y -{safetyRetractSteps}"   // X pushes, retract Y
                : $"JOG X -{safetyRetractSteps}";  // Y pushes, retract X

            await MoveAsync(retractCmd, ct);
        }

        if (azSteps != 0 && altSteps != 0)
            await MoveAsync($"MOVE AZ {azSteps} ALT {altSteps}", ct);
        else if (azSteps != 0)
            await MoveAsync($"MOVE AZ {azSteps}", ct);
        else if (altSteps != 0)
            await MoveAsync($"MOVE ALT {altSteps}", ct);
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
                    _lineQueue.Enqueue(line);
                    _lineAvailable.Release();
                }
                await Task.Yield();
            }
        }
        catch (OperationCanceledException) { }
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
                throw new InvalidOperationException($"Arduino error: {line}");
        }
    }

    private async Task<string> WaitForPrefixAsync(string prefix, CancellationToken ct)
    {
        while (true)
        {
            var line = await ReadLineAsync(ct);
            if (line.StartsWith(prefix, StringComparison.Ordinal)) return line;
            if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                throw new InvalidOperationException($"Arduino error: {line}");
        }
    }

    private void WriteLine(string cmd) => _port?.WriteLine(cmd);

    private void DrainQueue()
    {
        while (_lineQueue.TryDequeue(out _)) { }
        while (_lineAvailable.CurrentCount > 0) _lineAvailable.Wait(0);
    }

    public void Dispose() => Disconnect();
}
