using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.IO.Ports;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.ViewModel;

namespace AutoPolarAlign.NinaPlugin.Dockable;

[Export(typeof(NINA.Equipment.Interfaces.ViewModel.IDockableVM))]
public sealed class AutoPolarAlignVM : DockableVM
{
    private readonly ApaSerial     _serial = new();
    private ITppaClient?           _tppa;
    private AlignmentLoop?         _loop;
    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource _connectionCts = new();

    public PluginSettings Settings { get; } = PluginSettings.Load();

    // ── Connection state ──────────────────────────────────────────────────────

    private bool _isConnected;
    public bool IsConnected { get => _isConnected; set { _isConnected = value; RaisePropertyChanged(); } }

    private string _connectionStatus = "Disconnected";
    public string ConnectionStatus { get => _connectionStatus; set { _connectionStatus = value; RaisePropertyChanged(); } }

    // ── Alignment state ───────────────────────────────────────────────────────

    private string _statusText = "Waiting for connection…";
    public string StatusText { get => _statusText; set { _statusText = value; RaisePropertyChanged(); } }

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; set { _isRunning = value; RaisePropertyChanged(); } }

    // Shared gate for all manual motor moves (jog, move-to) — prevents ERROR:BUSY
    private bool _isMoving;
    public bool IsMoving { get => _isMoving; set { _isMoving = value; RaisePropertyChanged(); } }

    private int _currentIteration;
    public int CurrentIteration { get => _currentIteration; set { _currentIteration = value; RaisePropertyChanged(); } }

    private double _azError, _altError, _totalError;
    public double AzError    { get => _azError;    set { _azError    = value; RaisePropertyChanged(); } }
    public double AltError   { get => _altError;   set { _altError   = value; RaisePropertyChanged(); } }
    public double TotalError { get => _totalError; set { _totalError = value; RaisePropertyChanged(); } }

    private string _coeffAzText  = "learning…";
    private string _coeffAltText = "learning…";
    public string CoeffAzText  { get => _coeffAzText;  set { _coeffAzText  = value; RaisePropertyChanged(); } }
    public string CoeffAltText { get => _coeffAltText; set { _coeffAltText = value; RaisePropertyChanged(); } }

    // ── Firmware config (loaded from GET CONFIG on connect) ───────────────────

    private int  _fwSpeedX = 200, _fwSpeedY = 200, _fwSpeedZ = 200;
    private int  _fwAccelX = 100, _fwAccelY = 100, _fwAccelZ = 100;
    private int  _fwBacklashX, _fwBacklashY, _fwBacklashZ;
    private int  _fwAzMapX = 1, _fwAzMapY = -1;
    private int  _fwMicrostep = 8;
    private int  _fwMaxApproach = 20000;
    private int  _fwAltUpSign  = -1;

    public int FwSpeedX       { get => _fwSpeedX;      set { _fwSpeedX      = value; RaisePropertyChanged(); } }
    public int FwSpeedY       { get => _fwSpeedY;      set { _fwSpeedY      = value; RaisePropertyChanged(); } }
    public int FwSpeedZ       { get => _fwSpeedZ;      set { _fwSpeedZ      = value; RaisePropertyChanged(); } }
    public int FwAccelX       { get => _fwAccelX;      set { _fwAccelX      = value; RaisePropertyChanged(); } }
    public int FwAccelY       { get => _fwAccelY;      set { _fwAccelY      = value; RaisePropertyChanged(); } }
    public int FwAccelZ       { get => _fwAccelZ;      set { _fwAccelZ      = value; RaisePropertyChanged(); } }
    public int FwBacklashX    { get => _fwBacklashX;   set { _fwBacklashX   = value; RaisePropertyChanged(); } }
    public int FwBacklashY    { get => _fwBacklashY;   set { _fwBacklashY   = value; RaisePropertyChanged(); } }
    public int FwBacklashZ    { get => _fwBacklashZ;   set { _fwBacklashZ   = value; RaisePropertyChanged(); } }
    public int FwAzMapX       { get => _fwAzMapX;      set { _fwAzMapX      = value; RaisePropertyChanged(); } }
    public int FwAzMapY       { get => _fwAzMapY;      set { _fwAzMapY      = value; RaisePropertyChanged(); } }
    public int FwMicrostep    { get => _fwMicrostep;   set { _fwMicrostep   = value; RaisePropertyChanged(); } }
    public int FwMaxApproach  { get => _fwMaxApproach; set { _fwMaxApproach = value; RaisePropertyChanged(); } }
    public int FwAltUpSign    { get => _fwAltUpSign;   set { _fwAltUpSign   = value; RaisePropertyChanged(); } }

    public int[] MicrostepOptions { get; } = { 1, 2, 4, 8, 16, 32 };
    public int[] AzMapOptions     { get; } = { 1, -1 };
    public int[] AltUpSignOptions { get; } = { 1, -1 };

    // ── Motor positions ───────────────────────────────────────────────────────

    private long _posX, _posY, _posZ, _posAz, _posAlt;
    public long PositionX   { get => _posX;   set { _posX   = value; RaisePropertyChanged(); } }
    public long PositionY   { get => _posY;   set { _posY   = value; RaisePropertyChanged(); } }
    public long PositionZ   { get => _posZ;   set { _posZ   = value; RaisePropertyChanged(); } }
    public long PositionAz  { get => _posAz;  set { _posAz  = value; RaisePropertyChanged(); } }
    public long PositionAlt { get => _posAlt; set { _posAlt = value; RaisePropertyChanged(); } }

    // ── Touch state ───────────────────────────────────────────────────────────

    private bool _touchL, _touchR;
    public bool TouchL { get => _touchL; set { _touchL = value; RaisePropertyChanged(); } }
    public bool TouchR { get => _touchR; set { _touchR = value; RaisePropertyChanged(); } }

    private string _targetX = "0", _targetY = "0", _targetZ = "0";
    public string TargetX { get => _targetX; set { _targetX = value; RaisePropertyChanged(); } }
    public string TargetY { get => _targetY; set { _targetY = value; RaisePropertyChanged(); } }
    public string TargetZ { get => _targetZ; set { _targetZ = value; RaisePropertyChanged(); } }

    private string _moveSteps = "1000";
    public string MoveSteps { get => _moveSteps; set { _moveSteps = value; RaisePropertyChanged(); } }

    // ── Collections ───────────────────────────────────────────────────────────

    public ObservableCollection<string> Log           { get; } = new();
    public ObservableCollection<string> AvailablePorts { get; } = new();

    // ── Commands ──────────────────────────────────────────────────────────────

    // Single string avoids MultiBinding (caused startup hang when dock restored before plugin init)
    public string JogLegend =>
        $">>> = {(long)(Settings.ProbeSteps)}   " +
        $">> = {(long)(Settings.ProbeSteps * 0.5)}   " +
        $"> = {(long)(Settings.ProbeSteps * 0.1)} steps";

    public ICommand ConnectCommand            { get; }
    public ICommand DisconnectCommand         { get; }
    public ICommand StartCommand              { get; }
    public ICommand StopCommand               { get; }
    public ICommand HomeScrewsCommand         { get; }
    public ICommand ClearLogCommand           { get; }
    public ICommand CopyLogCommand            { get; }
    public ICommand RefreshPortsCommand       { get; }
    public ICommand RefreshPositionsCommand   { get; }
    public ICommand MoveToXCommand            { get; }
    public ICommand MoveToYCommand            { get; }
    public ICommand MoveToZCommand            { get; }
    public ICommand ApplyFirmwareCommand      { get; }
    public ICommand ReadFirmwareCommand       { get; }
    public ICommand SaveSettingsCommand       { get; }
    public ICommand SeekXCommand              { get; }
    public ICommand SeekYCommand              { get; }
    public ICommand MoveAzLCommand            { get; }
    public ICommand MoveAzRCommand            { get; }
    public ICommand MoveAltUpCommand          { get; }
    public ICommand MoveAltDownCommand        { get; }
    public ICommand HomeAzCommand             { get; }

    // Jog: 3 speeds × 2 directions × 3 axes = 18 commands
    public ICommand JogX_FwdFast  { get; }
    public ICommand JogX_FwdMid   { get; }
    public ICommand JogX_FwdSlow  { get; }
    public ICommand JogX_RevFast  { get; }
    public ICommand JogX_RevMid   { get; }
    public ICommand JogX_RevSlow  { get; }
    public ICommand JogY_FwdFast  { get; }
    public ICommand JogY_FwdMid   { get; }
    public ICommand JogY_FwdSlow  { get; }
    public ICommand JogY_RevFast  { get; }
    public ICommand JogY_RevMid   { get; }
    public ICommand JogY_RevSlow  { get; }
    public ICommand JogZ_FwdFast  { get; }
    public ICommand JogZ_FwdMid   { get; }
    public ICommand JogZ_FwdSlow  { get; }
    public ICommand JogZ_RevFast  { get; }
    public ICommand JogZ_RevMid   { get; }
    public ICommand JogZ_RevSlow  { get; }

    [ImportingConstructor]
    public AutoPolarAlignVM(IProfileService profileService) : base(profileService)
    {
        Title = "Auto Polar Align";

        var pg = PathGeometry.CreateFromGeometry(Geometry.Parse(Plugin.IconPathData));
        pg.FillRule = FillRule.EvenOdd; pg.Freeze();
        var gg = new GeometryGroup(); gg.Children.Add(pg); gg.Freeze();
        ImageGeometry = gg;

        // ── Commands ──
        ClearLogCommand         = new RelayCommand(() => Log.Clear());
        CopyLogCommand          = new RelayCommand(() =>
            Clipboard.SetText(string.Join(Environment.NewLine, Log)));
        ConnectCommand          = new AsyncRelayCommand(ManualConnectAsync,  () => !IsConnected);
        DisconnectCommand       = new RelayCommand(ManualDisconnect,         () => IsConnected);
        StartCommand            = new AsyncRelayCommand(StartLoopAsync,   () => IsConnected && !IsRunning);
        HomeScrewsCommand       = new AsyncRelayCommand(HomeScrewsAsync,  () => IsConnected && !IsRunning);
        StopCommand             = new RelayCommand(StopLoop,              () => IsRunning);
        RefreshPortsCommand     = new RelayCommand(RefreshPorts);
        RefreshPositionsCommand = new AsyncRelayCommand(RefreshPositionsAsync, () => IsConnected && !IsMoving);
        MoveToXCommand          = new AsyncRelayCommand(() => MoveToAsync("X", TargetX), () => IsConnected && !IsMoving);
        MoveToYCommand          = new AsyncRelayCommand(() => MoveToAsync("Y", TargetY), () => IsConnected && !IsMoving);
        MoveToZCommand          = new AsyncRelayCommand(() => MoveToAsync("Z", TargetZ), () => IsConnected && !IsMoving);
        ApplyFirmwareCommand    = new AsyncRelayCommand(ApplyFirmwareAsync,  () => IsConnected && !IsMoving);
        ReadFirmwareCommand     = new AsyncRelayCommand(ReadFirmwareAsync,   () => IsConnected && !IsMoving);
        SaveSettingsCommand     = new RelayCommand(Settings.Save);
        SeekXCommand            = new AsyncRelayCommand(SeekXAsync, () => IsConnected && !IsMoving);
        SeekYCommand            = new AsyncRelayCommand(SeekYAsync, () => IsConnected && !IsMoving);
        MoveAzLCommand          = new AsyncRelayCommand(() => MoveAzManualAsync("L"),    () => IsConnected && !IsMoving);
        MoveAzRCommand          = new AsyncRelayCommand(() => MoveAzManualAsync("R"),    () => IsConnected && !IsMoving);
        MoveAltUpCommand        = new AsyncRelayCommand(() => MoveAltManualAsync("UP"),  () => IsConnected && !IsMoving);
        MoveAltDownCommand      = new AsyncRelayCommand(() => MoveAltManualAsync("DOWN"), () => IsConnected && !IsMoving);
        HomeAzCommand           = new AsyncRelayCommand(HomeAzManualAsync,               () => IsConnected && !IsMoving);

        // All jog commands share the IsMoving gate — prevents ERROR:BUSY from concurrent moves
        Func<bool> canJog = () => IsConnected && !IsMoving;
        // >>> = full ProbeSteps, >> = half, > = tenth
        JogX_FwdFast = new AsyncRelayCommand(() => JogAsync("X", +1, 1.00), canJog);
        JogX_FwdMid  = new AsyncRelayCommand(() => JogAsync("X", +1, 0.50), canJog);
        JogX_FwdSlow = new AsyncRelayCommand(() => JogAsync("X", +1, 0.10), canJog);
        JogX_RevFast = new AsyncRelayCommand(() => JogAsync("X", -1, 1.00), canJog);
        JogX_RevMid  = new AsyncRelayCommand(() => JogAsync("X", -1, 0.50), canJog);
        JogX_RevSlow = new AsyncRelayCommand(() => JogAsync("X", -1, 0.10), canJog);
        JogY_FwdFast = new AsyncRelayCommand(() => JogAsync("Y", +1, 1.00), canJog);
        JogY_FwdMid  = new AsyncRelayCommand(() => JogAsync("Y", +1, 0.50), canJog);
        JogY_FwdSlow = new AsyncRelayCommand(() => JogAsync("Y", +1, 0.10), canJog);
        JogY_RevFast = new AsyncRelayCommand(() => JogAsync("Y", -1, 1.00), canJog);
        JogY_RevMid  = new AsyncRelayCommand(() => JogAsync("Y", -1, 0.50), canJog);
        JogY_RevSlow = new AsyncRelayCommand(() => JogAsync("Y", -1, 0.10), canJog);
        JogZ_FwdFast = new AsyncRelayCommand(() => JogAsync("Z", +1, 1.00), canJog);
        JogZ_FwdMid  = new AsyncRelayCommand(() => JogAsync("Z", +1, 0.50), canJog);
        JogZ_FwdSlow = new AsyncRelayCommand(() => JogAsync("Z", +1, 0.10), canJog);
        JogZ_RevFast = new AsyncRelayCommand(() => JogAsync("Z", -1, 1.00), canJog);
        JogZ_RevMid  = new AsyncRelayCommand(() => JogAsync("Z", -1, 0.50), canJog);
        JogZ_RevSlow = new AsyncRelayCommand(() => JogAsync("Z", -1, 0.10), canJog);

        // ── Wire serial log to UI ──
        _serial.Logged               += OnSerialLogged;
        _serial.TouchDetected        += OnTouchDetected;
        _serial.TouchReleased        += OnTouchReleased;
        _serial.UnexpectedDisconnect += OnUnexpectedDisconnect;
        Settings.PropertyChanged     += OnSettingsChanged;

        RefreshPorts();
    }

    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var p in SerialPort.GetPortNames()) AvailablePorts.Add(p);
    }

    private const int MaxLogLines = 400;

    private void InvokeOnUI(Action action)
    {
        if (Application.Current?.Dispatcher.CheckAccess() == true)
            action();
        else
            Application.Current?.Dispatcher.Invoke(action);
    }

    private void OnSerialLogged(string msg) => InvokeOnUI(() => AppendLog(msg));

    private void AppendLog(string msg)
    {
        Log.Add(msg);
        while (Log.Count > MaxLogLines) Log.RemoveAt(0);
    }

    // ── Connection management ─────────────────────────────────────────────────

    private async Task ManualConnectAsync()
    {
        _connectionCts?.Cancel();
        _connectionCts = new CancellationTokenSource();
        await TryConnectAsync(_connectionCts.Token);
        // After manual connect succeeds, start the reconnect loop.
        _ = ReconnectLoopAsync(_connectionCts.Token);
    }

    private void ManualDisconnect()
    {
        _connectionCts?.Cancel();
        _connectionCts = new CancellationTokenSource();
        _serial.Disconnect();
        IsConnected      = false;
        ConnectionStatus = "Disconnected.";
        StatusText       = "Disconnected.";
        _loop = null;
        _ = (_tppa?.DisposeAsync());
        _tppa = null;
    }

    private async Task ReconnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { break; }
            if (!IsConnected && !string.IsNullOrWhiteSpace(Settings.ComPort))
                await TryConnectAsync(ct);
        }
    }

    private async Task TryConnectAsync(CancellationToken ct)
    {
        ConnectionStatus = $"Connecting {Settings.ComPort}…";
        try
        {
            bool ok = await _serial.ConnectAsync(Settings.ComPort, ct);
            if (!ok) { ConnectionStatus = "IDENTIFY failed"; return; }

            var cfg = await _serial.QueryAsync("GET CONFIG", ct);
            ParseConfig(cfg);

            var pos = await _serial.QueryAsync("GET POS", ct);
            ParsePositions(pos);
            var touch = await _serial.QueryAsync("GET TOUCH", ct);
            ParseTouch(touch);

            RebuildTpaaAndLoop();

            IsConnected      = true;
            ConnectionStatus = $"Connected — {Settings.ComPort}";
            StatusText       = "Ready.";
        }
        catch (OperationCanceledException)
        {
            IsConnected      = false;
            ConnectionStatus = "Connect timeout — check port and Arduino.";
            StatusText       = "No response from Arduino within 10 s.";
        }
        catch (Exception ex)
        {
            IsConnected      = false;
            ConnectionStatus = $"Connect failed: {ex.Message}";
            StatusText       = ex.Message;
        }
    }

    private void OnUnexpectedDisconnect()
    {
        IsConnected      = false;
        ConnectionStatus = "Disconnected — reconnecting…";
        StatusText       = "Port closed unexpectedly.";
        _loop = null;
        _ = (_tppa?.DisposeAsync());
        _tppa = null;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginSettings.ProbeSteps))
            RaisePropertyChanged(nameof(JogLegend));
        if (e.PropertyName != nameof(PluginSettings.ComPort)) return;
        // Port changed — disconnect; user must reconnect manually.
        _serial.Disconnect();
        IsConnected      = false;
        ConnectionStatus = "Port changed — click Connect.";
        _loop = null;
        _ = (_tppa?.DisposeAsync());
        _tppa = null;
        _ = TryConnectAsync(_connectionCts.Token);
    }

    // ── Alignment loop ────────────────────────────────────────────────────────

    /// <summary>
    /// Creates (or recreates) _tppa and _loop to match the current SimulationMode setting.
    /// Safe to call at connect time and at every Start — ensures the right client is always used.
    /// </summary>
    private void RebuildTpaaAndLoop()
    {
        _ = _tppa?.DisposeAsync();

        if (Settings.SimulationMode)
        {
            _tppa = new TppaSimulator(_serial)
            {
                InitialAzErrorArcmin  = Settings.SimInitialAzError,
                InitialAltErrorArcmin = Settings.SimInitialAltError,
                TrueStepsPerArcminAz  = Settings.SimTrueStepsPerArcminAz,
                TrueStepsPerArcminAlt = Settings.SimTrueStepsPerArcminAlt,
                NoiseArcmin           = Settings.SimNoiseArcmin,
                PlateSolveDelayMs     = Settings.SimPlateSolveDelayMs,
            };
            AppendLog("[SIM] TPAA simulation mode active");
        }
        else
        {
            _tppa = new TppaWsClient(Settings);
        }

        _loop = new AlignmentLoop(_serial, _tppa, Settings);
        _loop.IterationCompleted += r => InvokeOnUI(() => OnIteration(r));
        _loop.LoopCompleted      += a => InvokeOnUI(() => OnLoopCompleted(a));
        _loop.StatusChanged      += s => InvokeOnUI(() => { StatusText = s; AppendLog(s); });
        if (_tppa is TppaWsClient ws)
            ws.LogMessage += s => InvokeOnUI(() => AppendLog(s));
    }

    private async Task StartLoopAsync()
    {
        if (!IsConnected) return;

        // Rebuild client + loop so SimulationMode is always respected,
        // even if it was toggled after the last connect.
        RebuildTpaaAndLoop();

        _loop!.ResetCoefficients();
        _loopCts         = new CancellationTokenSource();
        IsRunning        = true;
        CurrentIteration = 0;
        Log.Clear();
        CoeffAzText  = "learning…";
        CoeffAltText = "learning…";

        try
        {
            await _tppa!.ConnectAsync(_loopCts.Token);
            await _loop.RunAsync(_loopCts.Token);
        }
        catch (OperationCanceledException) { StatusText = "Stopped."; }
        catch (Exception ex)               { StatusText = $"Error: {ex.Message}"; }
        finally                            { IsRunning = false; }
    }

    private void StopLoop()
    {
        _loopCts?.Cancel();
        _ = _tppa?.StopAsync();
        _ = _serial.SendAsync("STOP");
    }

    private async Task HomeScrewsAsync()
    {
        if (_loop is null) return;
        await _loop.HomeScrewsAsync(CancellationToken.None);
    }

    // ── Jog & positions ───────────────────────────────────────────────────────

    private async Task JogAsync(string axis, int sign, double factor)
    {
        if (!IsConnected || IsMoving) return;
        IsMoving = true;
        try
        {
            long steps = (long)(sign * Settings.ProbeSteps * factor);
            await _serial.MoveAsync($"JOG {axis} {steps}", CancellationToken.None);
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! Jog error: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    private async Task MoveToAsync(string axis, string targetStr)
    {
        if (!IsConnected || IsMoving) return;
        if (!long.TryParse(targetStr, out long pos)) return;
        IsMoving = true;
        try
        {
            await _serial.MoveAsync($"MOVETO {axis} {pos}", CancellationToken.None);
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! Move error: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    private async Task RefreshPositionsAsync()
    {
        if (!IsConnected) return;
        var resp = await _serial.QueryAsync("GET POS", CancellationToken.None);
        ParsePositions(resp);
        var touch = await _serial.QueryAsync("GET TOUCH", CancellationToken.None);
        ParseTouch(touch);
    }

    // ── Firmware config ───────────────────────────────────────────────────────

    private async Task ReadFirmwareAsync()
    {
        if (!IsConnected) return;
        var ct  = CancellationToken.None;
        var cfg = await _serial.QueryAsync("GET CONFIG", ct);
        ParseConfig(cfg);
        var pos = await _serial.QueryAsync("GET POS", ct);
        ParsePositions(pos);
    }

    private async Task ApplyFirmwareAsync()
    {
        if (!IsConnected) return;
        var ct = CancellationToken.None;
        await _serial.SendAsync($"SET SPEED X {FwSpeedX}",    ct);
        await _serial.SendAsync($"SET SPEED Y {FwSpeedY}",    ct);
        await _serial.SendAsync($"SET SPEED Z {FwSpeedZ}",    ct);
        await _serial.SendAsync($"SET ACCEL X {FwAccelX}",    ct);
        await _serial.SendAsync($"SET ACCEL Y {FwAccelY}",    ct);
        await _serial.SendAsync($"SET ACCEL Z {FwAccelZ}",    ct);
        await _serial.SendAsync($"SET BACKLASH X {FwBacklashX}", ct);
        await _serial.SendAsync($"SET BACKLASH Y {FwBacklashY}", ct);
        await _serial.SendAsync($"SET BACKLASH Z {FwBacklashZ}", ct);
        string mx = FwAzMapX > 0 ? "+1" : "-1";
        string my = FwAzMapY > 0 ? "+1" : "-1";
        await _serial.SendAsync($"SET AZ_MAP {mx} {my}", ct);
        await _serial.SendAsync($"SET MICROSTEP_CFG {FwMicrostep}", ct);
        await _serial.SendAsync($"SET MAX_APPROACH {FwMaxApproach}", ct);
        string altSign = FwAltUpSign > 0 ? "+1" : "-1";
        await _serial.SendAsync($"SET ALT_UP_SIGN {altSign}", ct);
    }

    // ── Parsing helpers ───────────────────────────────────────────────────────

    private void ParseConfig(string cfg)
    {
        foreach (var part in cfg.Split('|'))
        {
            var kv = part.Split(':');
            if (kv.Length < 2) continue;
            var key = kv[0].Trim();
            var val = kv[1].Trim();
            switch (key)
            {
                // Speed values come back as floats (e.g. "200.00") — parse as double then round.
                case "SPEED_X": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sx)) FwSpeedX = (int)Math.Round(sx); break;
                case "SPEED_Y": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sy)) FwSpeedY = (int)Math.Round(sy); break;
                case "SPEED_Z": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sz)) FwSpeedZ = (int)Math.Round(sz); break;
                case "ACCEL_X": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ax)) FwAccelX = (int)Math.Round(ax); break;
                case "ACCEL_Y": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ay)) FwAccelY = (int)Math.Round(ay); break;
                case "ACCEL_Z": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double az)) FwAccelZ = (int)Math.Round(az); break;
                case "BACKLASH_X": if (int.TryParse(val, out int bx)) FwBacklashX = bx; break;
                case "BACKLASH_Y": if (int.TryParse(val, out int by)) FwBacklashY = by; break;
                case "BACKLASH_Z": if (int.TryParse(val, out int bz)) FwBacklashZ = bz; break;
                case "MICROSTEP_CFG": if (int.TryParse(val, out int ms)) FwMicrostep = ms; break;
                case "AZ_MAP":
                    var parts = val.Split(',');
                    if (parts.Length == 2)
                    {
                        FwAzMapX = parts[0].Trim().Contains('-') ? -1 : 1;
                        FwAzMapY = parts[1].Trim().Contains('-') ? -1 : 1;
                    }
                    break;
                case "MAX_APPROACH": if (int.TryParse(val, out int ma)) FwMaxApproach = ma; break;
                case "ALT_UP_SIGN": FwAltUpSign = val.Contains('-') ? -1 : 1; break;
            }
        }
    }

    private void ParsePositions(string pos)
    {
        foreach (var part in pos.Split('|'))
        {
            var kv = part.Split(':');
            if (kv.Length < 2) continue;
            switch (kv[0].Trim())
            {
                case "X":   if (long.TryParse(kv[1], out long x))   PositionX   = x;   break;
                case "Y":   if (long.TryParse(kv[1], out long y))   PositionY   = y;   break;
                case "Z":   if (long.TryParse(kv[1], out long z))   PositionZ   = z;   break;
                case "AZ":  if (long.TryParse(kv[1], out long az))  PositionAz  = az;  break;
                case "ALT": if (long.TryParse(kv[1], out long alt)) PositionAlt = alt; break;
            }
        }
    }

    private void ParseTouch(string resp)
    {
        // Format: L:0|R:1
        foreach (var part in resp.Split('|'))
        {
            var kv = part.Split(':');
            if (kv.Length < 2) continue;
            switch (kv[0].Trim())
            {
                case "L": TouchL = kv[1].Trim() == "1"; break;
                case "R": TouchR = kv[1].Trim() == "1"; break;
            }
        }
    }

    private void OnTouchDetected(string side)
    {
        // Raised on reader thread — marshal to UI thread.
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (side == "L") TouchL = true;
            else if (side == "R") TouchR = true;
        });
    }

    private void OnTouchReleased(string side)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (side == "L") TouchL = false;
            else if (side == "R") TouchR = false;
        });
    }

    // ── Seek ─────────────────────────────────────────────────────────────────

    private const int SeekMaxSteps = 200_000;

    private async Task SeekXAsync()
    {
        if (!IsConnected || IsMoving) return;
        IsMoving = true;
        try
        {
            await _serial.SeekAsync("X", SeekMaxSteps, CancellationToken.None);
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! SEEK X: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    private async Task SeekYAsync()
    {
        if (!IsConnected || IsMoving) return;
        IsMoving = true;
        try
        {
            await _serial.SeekAsync("Y", SeekMaxSteps, CancellationToken.None);
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! SEEK Y: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    // ── High-level MOVE commands ──────────────────────────────────────────────

    private async Task MoveAzManualAsync(string dir)
    {
        if (!IsConnected || IsMoving) return;
        if (!long.TryParse(MoveSteps, out long steps) || steps <= 0) return;
        IsMoving = true;
        try
        {
            long pos = await _serial.MoveAzAsync(dir, steps, CancellationToken.None);
            AppendLog($"MOVE AZ {dir} {steps} → az={pos}");
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! MOVE AZ {dir}: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    private async Task MoveAltManualAsync(string dir)
    {
        if (!IsConnected || IsMoving) return;
        if (!long.TryParse(MoveSteps, out long steps) || steps <= 0) return;
        IsMoving = true;
        try
        {
            long pos = await _serial.MoveAltAsync(dir, steps, CancellationToken.None);
            AppendLog($"MOVE ALT {dir} {steps} → alt={pos}");
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! MOVE ALT {dir}: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    private async Task HomeAzManualAsync()
    {
        if (!IsConnected || IsMoving) return;
        IsMoving = true;
        try
        {
            var (x, y) = await _serial.HomeAzAsync(CancellationToken.None);
            AppendLog($"HOME AZ → X={x} Y={y}");
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { AppendLog($"! HOME AZ: {ex.Message}"); }
        finally { IsMoving = false; }
    }

    // ── Iteration / loop events ───────────────────────────────────────────────

    private void OnIteration(IterationResult r)
    {
        CurrentIteration = r.Iteration;
        AzError   = r.AzErrorAfter;
        AltError  = r.AltErrorAfter;
        TotalError = r.ErrorAfter;
        CoeffAzText  = r.CoeffAz  is null ? "learning…" : $"{r.CoeffAz.Value:F1} st/'";
        CoeffAltText = r.CoeffAlt is null ? "learning…" : $"{r.CoeffAlt.Value:F1} st/'";

        // One compact line per correction showing per-axis before→after and steps moved
        string coeffStr = (r.CoeffAz is not null && r.CoeffAlt is not null)
            ? $"  coeff {r.CoeffAz.Value:F0}/{r.CoeffAlt.Value:F0}"
            : "";
        AppendLog(
            $"  #{r.Iteration}  " +
            $"AZ {r.AzErrorBefore:F3}'→{r.AzErrorAfter:F3}' {r.AzDirection}({r.AzSteps}st)  " +
            $"ALT {r.AltErrorBefore:F3}'→{r.AltErrorAfter:F3}' {r.AltDirection}({r.AltSteps}st)  " +
            $"×{r.ImprovementFactor:F2}{coeffStr}");
    }

    private void OnLoopCompleted(LoopCompletedArgs args)
    {
        IsRunning  = false;
        StatusText = args.Reason switch
        {
            LoopStopReason.Converged     => $"Converged! Final error: {args.FinalError:F2} arcmin after {args.Iterations} iterations.",
            LoopStopReason.MaxIterations => $"Max iterations reached. Final error: {args.FinalError:F2} arcmin.",
            LoopStopReason.Error         => $"Error: {args.ErrorMessage}",
            _                            => "Stopped."
        };
        AppendLog(StatusText);
    }
}
