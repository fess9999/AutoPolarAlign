using AstroCore.Serial;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// AstroCore's <see cref="SerialConnection"/>: auto-connect at start, maintaining the link as the
/// device is unplugged and plugged back in, back-off, manual Disconnect, Scan. Driven through
/// <see cref="SerialConnection.CheckNowAsync"/> so no test waits on the real poll timer.
/// </summary>
public class SerialConnectionTests
{
    private sealed class FakeLink : ISerialLink
    {
        public bool    IsConnected     { get; private set; }
        public string? FirmwareVersion { get; private set; }
        public List<string> Attempts   { get; } = new();
        public int Disconnects         { get; private set; }

        /// <summary>Per attempt: true = IDENTIFY answered, false = wrong device; or throw.</summary>
        public Func<string, bool> Answer { get; set; } = _ => true;

        public event Action? UnexpectedDisconnect;

        public Task<bool> ConnectAsync(string comPort, CancellationToken ct = default)
        {
            Attempts.Add(comPort);
            bool ok = Answer(comPort);
            IsConnected     = ok;
            FirmwareVersion = ok ? "1.1" : null;
            return Task.FromResult(ok);
        }

        public void Disconnect() { Disconnects++; IsConnected = false; FirmwareVersion = null; }

        /// <summary>The cable is pulled: the reader thread sees the port die.</summary>
        public void Yank() { IsConnected = false; FirmwareVersion = null; UnexpectedDisconnect?.Invoke(); }
    }

    private readonly FakeLink     _link  = new();
    private readonly List<string> _ports = new() { "COM3", "COM5" };
    private readonly List<string> _probed = new();
    private Func<string, bool> _isApa = p => p == "COM5";

    private SerialConnection Make(string port = "COM5", bool auto = true) =>
        new(_link, "APA", () => _ports.ToArray(),
            (p, _) => { lock (_probed) _probed.Add(p); return Task.FromResult(_isApa(p)); })
        {
            PortName     = port,
            AutoConnect  = auto,
            PollInterval = TimeSpan.FromHours(1),   // the test drives every check itself
            RetryDelays  = new[] { TimeSpan.FromMilliseconds(100) },
        };

    // Start() runs one check straight away on the watch loop; wait for it to settle.
    private static async Task Settle(SerialConnection c, Func<SerialConnection, bool> until)
    {
        for (int i = 0; i < 200 && !until(c); i++) await Task.Delay(10);
        Assert.True(until(c), $"state stuck at {c.State}: {c.Status}");
    }

    [Fact]
    public async Task AutoConnectOn_Start_OpensOnlyTheConfiguredPort()
    {
        using var c = Make();
        c.Start();
        await Settle(c, x => x.IsConnected);

        Assert.Equal(new[] { "COM5" }, _link.Attempts);
        Assert.Empty(_probed);   // auto-connect never scans
        Assert.Equal("Connected — COM5 (firmware 1.1)", c.Status);
    }

    [Fact]
    public async Task AutoConnectOff_Start_StaysDisconnected()
    {
        using var c = Make(auto: false);
        c.Start();
        await c.CheckNowAsync();

        Assert.Equal(ConnectionState.Disconnected, c.State);
        Assert.Empty(_link.Attempts);
    }

    [Fact]
    public async Task PortAbsent_Waits_ThenConnectsWhenPluggedIn()
    {
        _ports.Remove("COM5");
        using var c = Make();
        c.Start();
        await Settle(c, x => x.State == ConnectionState.Waiting);
        Assert.Contains("Waiting for COM5", c.Status);
        Assert.Empty(_link.Attempts);   // an absent port is never opened

        _ports.Add("COM5");
        await c.CheckNowAsync();

        Assert.True(c.IsConnected);
    }

    [Fact]
    public async Task Unplugged_WaitsForThePort_AndReconnectsWhenItReturns()
    {
        using var c = Make();
        await c.ConnectAsync();
        Assert.True(c.IsConnected);

        _ports.Remove("COM5");
        _link.Yank();
        Assert.Equal(ConnectionState.Waiting, c.State);
        await c.CheckNowAsync();
        Assert.Contains("Connection lost at", c.Status);
        Assert.Contains("waiting for COM5", c.Status);

        _ports.Add("COM5");
        await c.CheckNowAsync();

        Assert.True(c.IsConnected);
        Assert.Equal(new[] { "COM5", "COM5" }, _link.Attempts);
    }

    [Fact]
    public async Task ManualConnect_WithAutoConnectOff_IsAlsoMaintained()
    {
        using var c = Make(auto: false);
        c.Start();
        await c.ConnectAsync();
        _link.Yank();
        await c.CheckNowAsync();

        Assert.True(c.IsConnected);
        Assert.Equal(2, _link.Attempts.Count);
    }

    [Fact]
    public async Task FailedAttempt_BacksOff_InsteadOfReopeningEveryPoll()
    {
        // Each open reboots a Nano — a present-but-failing port must not be hammered.
        _link.Answer = _ => false;
        using var c = Make();
        await c.ConnectAsync();
        Assert.Equal(ConnectionState.Failed, c.State);
        Assert.Contains("no APA device answered", c.Status);
        Assert.Contains("retrying in", c.Status);

        await c.CheckNowAsync();
        Assert.Single(_link.Attempts);   // still inside the back-off

        await Task.Delay(150);
        await c.CheckNowAsync();
        Assert.Equal(2, _link.Attempts.Count);
    }

    [Fact]
    public async Task PortHeldByAnotherProgram_IsReportedAsInUse()
    {
        _link.Answer = _ => throw new UnauthorizedAccessException("Access to the path 'COM5' is denied.");
        using var c = Make();
        await c.ConnectAsync();

        Assert.Equal(ConnectionState.Failed, c.State);
        Assert.Contains("port in use by another program", c.Status);
    }

    [Fact]
    public async Task AfterConnectFailure_DisconnectsAndRetriesLater()
    {
        using var c = Make();
        c.AfterConnect = _ => throw new InvalidOperationException("GET CONFIG timed out");
        await c.ConnectAsync();

        Assert.Equal(ConnectionState.Failed, c.State);
        Assert.Contains("GET CONFIG timed out", c.Status);
        Assert.False(_link.IsConnected);
    }

    [Fact]
    public async Task ManualDisconnect_StopsReconnecting()
    {
        using var c = Make();
        c.Start();
        await Settle(c, x => x.IsConnected);

        c.Disconnect();
        await c.CheckNowAsync();

        Assert.Equal(ConnectionState.Disconnected, c.State);
        Assert.Single(_link.Attempts);
    }

    [Fact]
    public async Task PortChange_WhileConnected_MovesToTheNewPort()
    {
        _isApa = _ => true;
        using var c = Make();
        await c.ConnectAsync();

        c.PortName = "COM3";
        await c.CheckNowAsync();

        Assert.True(c.IsConnected);
        Assert.Equal(new[] { "COM5", "COM3" }, _link.Attempts);
        Assert.True(_link.Disconnects >= 1);
    }

    [Fact]
    public async Task Scan_ProbesEveryPort_AndAdoptsTheOneThatAnswers()
    {
        _ports.Add("COM7");
        _isApa = p => p == "COM7";
        using var c = Make(port: "COM3", auto: false);
        var changed = new List<string?>();
        c.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var found = await c.ScanAsync();

        Assert.Equal("COM7", found);
        Assert.Equal(new[] { "COM3", "COM5", "COM7" }, _probed.OrderBy(p => p));
        Assert.Equal("COM7", c.PortName);
        Assert.Contains(nameof(SerialConnection.PortName), changed);   // the plugin persists it from this
        Assert.True(c.IsConnected);
    }

    [Fact]
    public async Task Scan_NothingFound_SaysSo_AndLeavesThePortAlone()
    {
        _isApa = _ => false;
        using var c = Make(port: "COM5", auto: false);

        Assert.Null(await c.ScanAsync());

        Assert.Equal(ConnectionState.Failed, c.State);
        Assert.Contains("no APA device on COM3, COM5", c.Status);
        Assert.Equal("COM5", c.PortName);
        Assert.Empty(_link.Attempts);
    }
}
