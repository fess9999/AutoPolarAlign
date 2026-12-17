using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.IO;
using AstroCore.Serial;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AstroCore.Wpf;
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
    private readonly ApaSerial     _serial = ApaConnection.Instance.Serial;
    private ITppaClient?           _tppa;
    private AlignmentLoop?         _loop;
    private CancellationTokenSource? _loopCts;

    public PluginSettings    Settings => PluginSettings.Instance;
    public PresetsController Presets  => PresetsController.Instance;

    // ── Connection state ──────────────────────────────────────────────────────

    // Owned by ApaConnection (plugin level) — port, Connect/Disconnect/Scan and AutoConnect are
    // on the Options page; the panel shows the state and gates its commands on it.
    public SerialConnection Connection => ApaConnection.Instance.Connection;
    public bool IsConnected => Connection.IsConnected;
    private bool _wasConnected;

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

    private string _azErrorText  = "—";
    private string _altErrorText = "—";
    private string _totalErrorText = "—";
    public string AzErrorText    { get => _azErrorText;    set { _azErrorText    = value; RaisePropertyChanged(); } }
    public string AltErrorText   { get => _altErrorText;   set { _altErrorText   = value; RaisePropertyChanged(); } }
    public string TotalErrorText { get => _totalErrorText; set { _totalErrorText = value; RaisePropertyChanged(); } }

    // The reading taken at the top of the current outer iteration, before any correction —
    // stays fixed across all of that iteration's inner corrections, unlike AzErrorText/etc.
    private string _initialAzErrorText    = "—";
    private string _initialAltErrorText   = "—";
    private string _initialTotalErrorText = "—";
    public string InitialAzErrorText    { get => _initialAzErrorText;    set { _initialAzErrorText    = value; RaisePropertyChanged(); } }
    public string InitialAltErrorText   { get => _initialAltErrorText;   set { _initialAltErrorText   = value; RaisePropertyChanged(); } }
    public string InitialTotalErrorText { get => _initialTotalErrorText; set { _initialTotalErrorText = value; RaisePropertyChanged(); } }

    private string _coeffAzText  = "learning…";
    private string _coeffAltText = "learning…";
    public string CoeffAzText  { get => _coeffAzText;  set { _coeffAzText  = value; RaisePropertyChanged(); } }
    public string CoeffAltText { get => _coeffAltText; set { _coeffAltText = value; RaisePropertyChanged(); } }

    // ── Firmware config (loaded from GET CONFIG on connect) ───────────────────

    // Defaults match the firmware's (config.h), so the panel never shows values the controller doesn't have.
    // Apply stays disabled until GET CONFIG has filled them in from the controller (_fwConfigRead).
    private int  _fwSpeedX = 1500, _fwSpeedY = 1500, _fwSpeedZ = 1500;
    private int  _fwAccelX = 2000, _fwAccelY = 2000, _fwAccelZ = 2000;
    private int  _fwBacklashX, _fwBacklashY, _fwBacklashZ;
    private int  _fwAzMapX = -1, _fwAzMapY = 1;
    private int  _fwMicrostep = 1;
    private int  _fwMaxApproach = 20000;
    private int  _fwAltUpSign  = -1;
    private int  _fwHomePreload = 300;
    private bool _fwHasHomePreload;   // firmware ≥ 1.3 reported HOME_PRELOAD in GET CONFIG
    private bool _fwConfigRead;       // GET CONFIG succeeded since the last connect: Apply is allowed

    public int FwSpeedX       { get => _fwSpeedX;      set { _fwSpeedX      = value; RaisePropertyChanged(); } }
    public int FwSpeedY       { get => _fwSpeedY;      set { _fwSpeedY      = value; RaisePropertyChanged(); } }
    public int FwSpeedZ       { get => _fwSpeedZ;      set { _fwSpeedZ      = value; RaisePropertyChanged(); } }
    public int FwAccelX       { get => _fwAccelX;      set { _fwAccelX      = value; RaisePropertyChanged(); } }
    public int FwAccelY       { get => _fwAccelY;      set { _fwAccelY      = value; RaisePropertyChanged(); } }
    public int FwAccelZ       { get => _fwAccelZ;      set { _fwAccelZ      = value; RaisePropertyChanged(); } }
    public int FwBacklashX    { get => _fwBacklashX;   set { _fwBacklashX   = value; RaisePropertyChanged(); } }
    public int FwBacklashY    { get => _fwBacklashY;   set { _fwBacklashY   = value; RaisePropertyChanged(); } }
    public int FwBacklashZ    { get => _fwBacklashZ;   set { _fwBacklashZ   = value; RaisePropertyChanged(); } }
    /// <summary>JOG sign that drives the X (left) screw towards the peg. The firmware's MOVE AZ needs the Y
    /// sign to be its opposite (Y's retract direction), so setting X sets Y as well.</summary>
    public int FwAzMapX       { get => _fwAzMapX;      set { _fwAzMapX = value; _fwAzMapY = -value; RaisePropertyChanged(); RaisePropertyChanged(nameof(FwAzMapY)); } }
    public int FwAzMapY       { get => _fwAzMapY;      private set { _fwAzMapY = value; RaisePropertyChanged(); } }
    public int FwMicrostep    { get => _fwMicrostep;   set { _fwMicrostep   = value; RaisePropertyChanged(); } }
    public int FwMaxApproach  { get => _fwMaxApproach; set { _fwMaxApproach = value; RaisePropertyChanged(); } }
    public int FwAltUpSign    { get => _fwAltUpSign;   set { _fwAltUpSign   = value; RaisePropertyChanged(); } }
    /// <summary>HOME AZ preload (fw 1.3): steps both screws are driven into the peg together once both touch.</summary>
    public int FwHomePreload  { get => _fwHomePreload; set { _fwHomePreload = value; RaisePropertyChanged(); } }
    public bool FwHasHomePreload { get => _fwHasHomePreload; private set { _fwHasHomePreload = value; RaisePropertyChanged(); } }

    public int[] MicrostepOptions { get; } = { 1, 2, 4, 8, 16, 32 };
    public int[] AzMapOptions     { get; } = { 1, -1 };
    public int[] AltUpSignOptions { get; } = { 1, -1 };

    // ── Motor positions ───────────────────────────────────────────────────────

    private long _posAz, _posAlt;
    public long PositionAz  { get => _posAz;  set { _posAz  = value; RaisePropertyChanged(); } }
    public long PositionAlt { get => _posAlt; set { _posAlt = value; RaisePropertyChanged(); } }

    // ── Touch state ───────────────────────────────────────────────────────────

    private bool _touchL, _touchR;
    public bool TouchL { get => _touchL; set { _touchL = value; RaisePropertyChanged(); } }
    public bool TouchR { get => _touchR; set { _touchR = value; RaisePropertyChanged(); } }

    // ── Motor visualisation state ─────────────────────────────────────────────

    private string _vizPhase = "Idle";
    private string _vizAzDir = "";
    private string _vizAltDir = "";
    private long   _vizStepsAz, _vizStepsAlt;

    private void SetVizPhase(MotorPhaseInfo info) =>
        SetVizPhase(info.Phase, info.AzDir, info.AltDir, info.StepsAz, info.StepsAlt);

    private void SetVizPhase(string phase, string azDir = "", string altDir = "",
                              long stepsAz = 0, long stepsAlt = 0)
    {
        _vizPhase   = phase;
        _vizAzDir   = azDir;
        _vizAltDir  = altDir;
        _vizStepsAz = stepsAz;
        _vizStepsAlt = stepsAlt;
        foreach (var n in _vizPropNames) RaisePropertyChanged(n);
    }

    private static readonly string[] _vizPropNames =
    [
        nameof(VizMotorX), nameof(VizMotorY), nameof(VizMotorZ),
        nameof(VizArrowZUp), nameof(VizArrowZDown),
        nameof(VizStepsX), nameof(VizStepsY), nameof(VizStepsZ),
        nameof(VizPegActive), nameof(VizPhaseLabel),
    ];

    // "Idle" | "Push" | "Retract" | "Home"
    public string VizMotorX => _vizPhase switch
    {
        "HomeAZ"                                    => "Home",
        "MoveAZ" or "Both" when _vizAzDir == "R"   => "Push",
        "MoveAZ" or "Both"                          => "Retract",
        _                                           => "Idle",
    };
    public string VizMotorY => _vizPhase switch
    {
        "HomeAZ"                                    => "Home",
        "MoveAZ" or "Both" when _vizAzDir == "L"   => "Push",
        "MoveAZ" or "Both"                          => "Retract",
        _                                           => "Idle",
    };
    // "Idle" | "Alt"
    public string VizMotorZ  => _vizPhase is "MoveALT" or "Both" ? "Alt" : "Idle";

    public bool VizArrowZUp   => VizMotorZ == "Alt" && _vizAltDir == "UP";
    public bool VizArrowZDown => VizMotorZ == "Alt" && _vizAltDir == "DOWN";
    public bool VizPegActive  => _vizPhase is "MoveAZ" or "Both";

    public string VizStepsX => VizMotorX != "Idle" ? FormatVizSteps(_vizStepsAz)  : "";
    public string VizStepsY => VizMotorY != "Idle" ? FormatVizSteps(_vizStepsAz)  : "";
    public string VizStepsZ => VizMotorZ != "Idle" ? FormatVizSteps(_vizStepsAlt) : "";

    public string VizPhaseLabel => _vizPhase switch
    {
        "HomeAZ"  => "HOME AZ",
        "MoveAZ"  => $"MOVE AZ {_vizAzDir}",
        "MoveALT" => $"MOVE ALT {_vizAltDir}",
        "Both"    => $"MOVE AZ {_vizAzDir}  +  ALT {_vizAltDir}",
        _         => "",
    };

    private static string FormatVizSteps(long steps)
    {
        if (steps <= 0)    return "";
        if (steps >= 1000) return $"{steps / 1000.0:F0}k st";
        return $"{steps} st";
    }

    private string _moveSteps = "1000";
    public string MoveSteps { get => _moveSteps; set { _moveSteps = value; RaisePropertyChanged(); } }

    private StreamWriter? _runLog;
    private StreamWriter? _sessionLog;

    // ── Collections ───────────────────────────────────────────────────────────

    public ObservableCollection<ErrorChartPoint> ChartPoints { get; } = new();

    // ── Error Trend chart zoom ───────────────────────────────────────────────
    // >1 zooms in (shrinks the Y range), <1 zooms out. Persists across runs — it's a
    // viewing preference, not tied to a run's data — same clamp as ErrorChartControl's
    // own mouse-wheel zoom so the buttons and the wheel can't disagree on the range.
    private double _chartZoom = 1.0;
    public double ChartZoom { get => _chartZoom; set { _chartZoom = value; RaisePropertyChanged(); } }

    // ── Commands ──────────────────────────────────────────────────────────────

    public ICommand StartCommand              { get; }
    public ICommand StopCommand               { get; }
    public ICommand HomeScrewsCommand         { get; }
    public ICommand ResetLearningCommand      { get; }
    public ICommand RefreshPositionsCommand   { get; }
    public ICommand ApplyFirmwareCommand      { get; }
    public ICommand ReadFirmwareCommand       { get; }
    public ICommand MoveAzLCommand            { get; }
    public ICommand MoveAzRCommand            { get; }
    public ICommand MoveAltUpCommand          { get; }
    public ICommand MoveAltDownCommand        { get; }
    public ICommand HomeAzCommand             { get; }
    public ICommand ChartZoomInCommand        { get; }
    public ICommand ChartZoomOutCommand       { get; }
    public ICommand ChartZoomResetCommand     { get; }

    // Jog: 2 directions × 3 axes = 6 commands; step count from MoveSteps field
    public ICommand JogX_Fwd { get; }
    public ICommand JogX_Rev { get; }
    public ICommand JogY_Fwd { get; }
    public ICommand JogY_Rev { get; }
    public ICommand JogZ_Fwd { get; }
    public ICommand JogZ_Rev { get; }

    [ImportingConstructor]
    public AutoPolarAlignVM(IProfileService profileService) : base(profileService)
    {
        Title = "Auto Polar Align";

        var pg = PathGeometry.CreateFromGeometry(Geometry.Parse(Plugin.IconPathData));
        pg.FillRule = FillRule.EvenOdd; pg.Freeze();
        var gg = new GeometryGroup(); gg.Children.Add(pg); gg.Freeze();
        ImageGeometry = gg;

        // ── Commands ──
        StartCommand            = new AsyncRelayCommand(StartLoopAsync,   () => IsConnected && !IsRunning);
        HomeScrewsCommand       = new AsyncRelayCommand(HomeScrewsAsync,  () => IsConnected && !IsRunning);
        ResetLearningCommand    = new RelayCommand(ResetLearning,         () => !IsRunning);
        StopCommand             = new RelayCommand(StopLoop,              () => IsRunning);
        RefreshPositionsCommand = new AsyncRelayCommand(RefreshPositionsAsync, () => IsConnected && !IsMoving);
        ApplyFirmwareCommand    = new AsyncRelayCommand(ApplyFirmwareAsync,  () => IsConnected && !IsMoving && _fwConfigRead);
        ReadFirmwareCommand     = new AsyncRelayCommand(ReadFirmwareAsync,   () => IsConnected && !IsMoving);
        MoveAzLCommand          = new AsyncRelayCommand(() => MoveAzManualAsync("L"),    () => IsConnected && !IsMoving);
        MoveAzRCommand          = new AsyncRelayCommand(() => MoveAzManualAsync("R"),    () => IsConnected && !IsMoving);
        MoveAltUpCommand        = new AsyncRelayCommand(() => MoveAltManualAsync("UP"),  () => IsConnected && !IsMoving);
        MoveAltDownCommand      = new AsyncRelayCommand(() => MoveAltManualAsync("DOWN"), () => IsConnected && !IsMoving);
        HomeAzCommand           = new AsyncRelayCommand(HomeAzManualAsync,               () => IsConnected && !IsMoving);
        ChartZoomInCommand      = new RelayCommand(() => ChartZoom = Math.Clamp(ChartZoom * 1.25, ErrorChartControl.MinZoom, ErrorChartControl.MaxZoom));
        ChartZoomOutCommand     = new RelayCommand(() => ChartZoom = Math.Clamp(ChartZoom * 0.8,  ErrorChartControl.MinZoom, ErrorChartControl.MaxZoom));
        ChartZoomResetCommand   = new RelayCommand(() => ChartZoom = 1.0);

        // All jog commands share the IsMoving gate — prevents ERROR:BUSY from concurrent moves
        Func<bool> canJog = () => IsConnected && !IsMoving;
        JogX_Fwd = new AsyncRelayCommand(() => JogAsync("X", +1), canJog);
        JogX_Rev = new AsyncRelayCommand(() => JogAsync("X", -1), canJog);
        JogY_Fwd = new AsyncRelayCommand(() => JogAsync("Y", +1), canJog);
        JogY_Rev = new AsyncRelayCommand(() => JogAsync("Y", -1), canJog);
        JogZ_Fwd = new AsyncRelayCommand(() => JogAsync("Z", +1), canJog);
        JogZ_Rev = new AsyncRelayCommand(() => JogAsync("Z", -1), canJog);

        // ── Wire serial log to UI ──
        _serial.Logged += OnSerialLogged;
        Presets.Logged += msg => { var at = DateTime.Now; InvokeOnUI(() => WriteToLog(msg, at)); };
        _serial.TouchDetected        += OnTouchDetected;
        _serial.TouchReleased        += OnTouchReleased;
        Connection.StateChanged      += (_, _) => OnConnectionStateChanged();
        OnConnectionStateChanged();   // NINA may build the panel after the plugin has already connected
        OpenRunLog();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CloseRunLog();
    }

    private void InvokeOnUI(Action action)
    {
        if (Application.Current?.Dispatcher.CheckAccess() == true)
            action();
        else
            Application.Current?.Dispatcher.Invoke(action);
    }

    // Every log line is stamped when its event happens, not when the UI thread gets round to
    // writing it — the post-move analysis (item 15) lines these up with NINA's millisecond log.
    private void OnSerialLogged(string msg)
    {
        var at = DateTime.Now;
        InvokeOnUI(() => WriteToLog(msg, at));
    }

    private static string LogDir => Path.Combine(ApaFiles.Store.Dir, "logs");

    private void OpenRunLog()
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var path = Path.Combine(LogDir, $"run_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
            _runLog = new StreamWriter(path, append: false, System.Text.Encoding.UTF8) { AutoFlush = true };
            _runLog.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] NINA run started");
        }
        catch { _runLog = null; }
    }

    private void CloseRunLog()
    {
        try
        {
            _runLog?.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] NINA run ended");
            _runLog?.Dispose();
        }
        catch { }
        _runLog = null;
    }

    private void OpenSessionLog()
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var path = Path.Combine(LogDir, $"session_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
            _sessionLog = new StreamWriter(path, append: false, System.Text.Encoding.UTF8) { AutoFlush = true };
            _sessionLog.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] Session started");
            var presetName = Presets.SelectedPreset ?? PresetsController.DefaultPresetName;
            _sessionLog.WriteLine($"Preset: {presetName}");
            _sessionLog.WriteLine($"Parameters: {AlignPreset.From(presetName, Settings).ToJson()}");

            // Learned calibration carried in from previous sessions (persisted in
            // calibration.json, independent of preset) — logged up front so a run can be
            // diagnosed without cross-referencing that file separately.
            var azCoeff = AlignmentLoop.CurrentAzModel(Settings)?.Describe() ?? "learning…";
            var altCoeff = Settings.Calibration.CoeffSamplesAlt.Count == 0
                ? "learning…" : $"{AlignmentLoop.Median(Settings.Calibration.CoeffSamplesAlt):F1} st/' (n={Settings.Calibration.CoeffSamplesAlt.Count})";
            var altBacklash = Settings.Calibration.BacklashTotalStepsAlt.Count == 0
                ? "learning…" : $"median total dead travel {AlignmentLoop.Median(Settings.Calibration.BacklashTotalStepsAlt):F0}st (n={Settings.Calibration.BacklashTotalStepsAlt.Count})";
            _sessionLog.WriteLine($"Coeff AZ: {azCoeff}");
            _sessionLog.WriteLine($"Coeff ALT: {altCoeff}");
            _sessionLog.WriteLine($"ALT backlash: {altBacklash}");            _sessionLog.WriteLine($"Post-move results skipped: {Settings.PostMoveResultsToSkip} (TEMPORARY item-15 workaround; 0 = off, settings.json PostMoveResultsToSkip)");
            _sessionLog.WriteLine($"Post-move settle reads: {Settings.PostMoveSettleReads} (data collection; 0 = off, settings.json PostMoveSettleReads)");
            _sessionLog.WriteLine("Timestamps: local clock, milliseconds, stamped when each event happened — directly comparable with NINA's own log.");
        }
        catch { _sessionLog = null; }
    }

    private void CloseSessionLog()
    {
        try
        {
            _sessionLog?.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] Session ended");
            _sessionLog?.Dispose();
        }
        catch { }
        _sessionLog = null;
    }

    private void WriteToLog(string msg, DateTime? at = null)
    {
        var line = $"[{(at ?? DateTime.Now):HH:mm:ss.fff}] {msg}";
        try { _runLog?.WriteLine(line); } catch { }
        try { _sessionLog?.WriteLine(line); } catch { }
    }

    // ── Connection ────────────────────────────────────────────────────────────

    // Raised on the UI thread by SerialConnection. On connecting, read the controller's state
    // and build the TPPA client + loop; on losing it, drop them — a run in progress has
    // already failed on its next serial command.
    private void OnConnectionStateChanged()
    {
        RaisePropertyChanged(nameof(IsConnected));
        if (IsConnected == _wasConnected) return;
        _wasConnected = IsConnected;

        if (IsConnected)
        {
            _ = OnConnectedAsync();
            return;
        }
        _fwConfigRead = false;
        StatusText = Connection.State == ConnectionState.Disconnected
            ? "Disconnected." : "Controller disconnected — waiting for it to come back.";
        _loop = null;
        _ = (_tppa?.DisposeAsync());
        _tppa = null;
    }

    private async Task OnConnectedAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            ParseConfig(await _serial.QueryAsync("GET CONFIG", timeout.Token));
            ParsePositions(await _serial.QueryAsync("GET POS", timeout.Token));
            ParseTouch(await _serial.QueryAsync("GET TOUCH", timeout.Token));
            RebuildTpaaAndLoop();
            StatusText = "Ready.";
        }
        catch (Exception ex)
        {
            StatusText = $"Connected, but reading the controller failed: {ex.Message}";
            WriteToLog(StatusText);
        }
    }

    // ── Alignment loop ────────────────────────────────────────────────────────

    /// <summary>
    /// Creates (or recreates) _tppa and _loop. Safe to call at connect time and at every
    /// Start — ensures a fresh client/loop pair with the current Settings each run.
    /// </summary>
    private void RebuildTpaaAndLoop()
    {
        _ = _tppa?.DisposeAsync();

        var ws = new TppaWsClient(Settings);
        ws.LogMessage += s => { var at = DateTime.Now; InvokeOnUI(() => WriteToLog(s, at)); };
        _tppa = ws;

        _loop = new AlignmentLoop(_serial, _tppa, Settings);
        _loop.IterationCompleted  += r    => InvokeOnUI(() => OnIteration(r));
        _loop.MeasurementReceived += m    => InvokeOnUI(() => OnMeasurement(m));
        _loop.LoopCompleted       += a    => InvokeOnUI(() => OnLoopCompleted(a));
        _loop.StatusChanged       += s    => { var at = DateTime.Now; InvokeOnUI(() => { StatusText = s; WriteToLog(s, at); }); };
        _loop.Diagnostic          += s    => { var at = DateTime.Now; InvokeOnUI(() => WriteToLog(s, at)); };
        _loop.PhaseChanged        += info => InvokeOnUI(() => SetVizPhase(info));
    }

    private async Task StartLoopAsync()
    {
        if (!IsConnected) return;

        // Rebuild client + loop with the current Settings each run.
        RebuildTpaaAndLoop();

        _loopCts         = new CancellationTokenSource();
        IsRunning        = true;
        CurrentIteration = 0;
        ChartPoints.Clear();
        CoeffAzText  = AlignmentLoop.CurrentAzModel(Settings)?.Compact() ?? "learning…";
        CoeffAltText = Settings.Calibration.CoeffSamplesAlt.Count == 0 ? "learning…" : $"{AlignmentLoop.Median(Settings.Calibration.CoeffSamplesAlt):F1} st/' (n={Settings.Calibration.CoeffSamplesAlt.Count})";

        OpenSessionLog();
        try
        {
            await _tppa!.ConnectAsync(_loopCts.Token);
            await _loop!.RunAsync(_loopCts.Token);
        }
        catch (OperationCanceledException) { StatusText = "Stopped."; WriteToLog("Stopped."); }
        catch (Exception ex)               { StatusText = $"Error: {ex.Message}"; WriteToLog($"Error: {ex.Message}"); }
        finally
        {
            IsRunning = false;
            CloseSessionLog();
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await (_tppa?.StopAsync(stopCts.Token) ?? Task.CompletedTask); } catch { }
        }
    }

    private void StopLoop()
    {
        _loopCts?.Cancel();
        _serial.EmergencyStop();
        SetVizPhase("Idle");
    }

    private async Task HomeScrewsAsync()
    {
        if (_loop is null) return;
        await _loop.HomeScrewsAsync(CancellationToken.None);
    }

    private void ResetLearning()
    {
        _loop?.ResetAll();
        CoeffAzText  = "learning…";
        CoeffAltText = "learning…";
        StatusText   = "Coefficient learning reset.";
    }

    // ── Jog & positions ───────────────────────────────────────────────────────

    private async Task JogAsync(string axis, int sign)
    {
        if (!IsConnected || IsMoving) return;
        if (!long.TryParse(MoveSteps, out long steps) || steps <= 0) return;
        IsMoving = true;
        try
        {
            await _serial.MoveAsync($"JOG {axis} {sign * steps}", CancellationToken.None);            await RefreshPositionsAsync();
        }
        catch (Exception ex) { StatusText = $"Jog error: {ex.Message}"; WriteToLog($"Jog error: {ex.Message}"); }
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
        if (!IsConnected || !_fwConfigRead) return;
        if (FwAzMapX == FwAzMapY)
        {
            WriteToLog("Not applied: AZ map X and Y must have opposite signs, or both screws drive into the peg together.");
            return;
        }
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
        // Firmware before 1.3 has no HOME_PRELOAD and would answer ERROR — send only when it reported one.
        if (FwHasHomePreload)
            await _serial.SendAsync($"SET HOME_PRELOAD {FwHomePreload}", ct);
    }

    // ── Parsing helpers ───────────────────────────────────────────────────────

    private void ParseConfig(string cfg)
    {
        bool hasPreload = false;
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
                        // Show what the controller holds, even an invalid same-sign pair (Apply refuses it).
                        _fwAzMapX = parts[0].Trim().Contains('-') ? -1 : 1;
                        RaisePropertyChanged(nameof(FwAzMapX));
                        FwAzMapY = parts[1].Trim().Contains('-') ? -1 : 1;
                        _fwConfigRead = true;
                    }
                    break;
                case "MAX_APPROACH": if (int.TryParse(val, out int ma)) FwMaxApproach = ma; break;
                case "ALT_UP_SIGN": FwAltUpSign = val.Contains('-') ? -1 : 1; break;
                case "HOME_PRELOAD": if (int.TryParse(val, out int hp)) { FwHomePreload = hp; hasPreload = true; } break;
            }
        }
        FwHasHomePreload = hasPreload;
        InvokeOnUI(CommandManager.InvalidateRequerySuggested);   // Apply may now be enabled
    }

    private void ParsePositions(string pos)
    {
        foreach (var part in pos.Split('|'))
        {
            var kv = part.Split(':');
            if (kv.Length < 2) continue;
            switch (kv[0].Trim())
            {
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

    // ── High-level MOVE commands ──────────────────────────────────────────────

    private async Task MoveAzManualAsync(string dir)
    {
        if (!IsConnected || IsMoving) return;
        if (!long.TryParse(MoveSteps, out long steps) || steps <= 0) return;
        IsMoving = true;
        SetVizPhase("MoveAZ", dir, "", steps, 0);
        try
        {
            Settings.Calibration.RecordAzPush(dir);   // the next run's first push is judged against it
            long pos = await _serial.MoveAzAsync(dir, steps, CancellationToken.None);
            StatusText = $"MOVE AZ {dir} {steps} → az={pos}";
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { StatusText = $"MOVE AZ {dir} error: {ex.Message}"; }
        finally { IsMoving = false; SetVizPhase("Idle"); }
    }

    private async Task MoveAltManualAsync(string dir)
    {
        if (!IsConnected || IsMoving) return;
        if (!long.TryParse(MoveSteps, out long steps) || steps <= 0) return;
        IsMoving = true;
        SetVizPhase("MoveALT", "", dir, 0, steps);
        try
        {
            long pos = await _serial.MoveAltAsync(dir, steps, CancellationToken.None);
            StatusText = $"MOVE ALT {dir} {steps} → alt={pos}";
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { StatusText = $"MOVE ALT {dir} error: {ex.Message}"; }
        finally { IsMoving = false; SetVizPhase("Idle"); }
    }

    private async Task HomeAzManualAsync()
    {
        if (!IsConnected || IsMoving) return;
        IsMoving = true;
        SetVizPhase("HomeAZ");
        try
        {
            var (x, y) = await _serial.HomeAzAsync(CancellationToken.None);
            StatusText = $"HOME AZ → X={x} Y={y}";
            await RefreshPositionsAsync();
        }
        catch (Exception ex) { StatusText = $"HOME AZ error: {ex.Message}"; }
        finally { IsMoving = false; SetVizPhase("Idle"); }
    }

    // ── Iteration / loop events ───────────────────────────────────────────────

    /// <summary>
    /// Every fresh TPPA reading, in arrival order — the iteration-start 3-point measure as well
    /// as each post-correction in-cycle read. Drives the "Polar Error" block and the error chart.
    /// </summary>
    /// <remarks>
    /// These used to be driven from <see cref="OnIteration"/>, which only runs after a
    /// <i>correction</i>. A converged run exits through the loop's top-of-iteration gate, so its
    /// winning measurement never produced an IterationCompleted and the panel stayed frozen on the
    /// previous reading — reported from the rig 2026-09-08, where a run that finished at 0'21.1"
    /// displayed 1'34.4". Driving off measurements also puts the iteration-start readings on the
    /// chart, which the old path skipped for iterations 2+ — those are exactly the points where
    /// the inter-iteration jumps show up.
    /// </remarks>
    private void OnMeasurement(MeasurementInfo m)
    {
        AzError    = m.AzError;
        AltError   = m.AltError;
        TotalError = m.TotalError;
        AzErrorText    = Dms.Format(m.AzError);
        AltErrorText   = Dms.Format(m.AltError);
        TotalErrorText = Dms.Format(m.TotalError);

        ChartPoints.Add(new ErrorChartPoint
        {
            AzError    = m.AzError,
            AltError   = m.AltError,
            TotalError = m.TotalError,
            IterationStart = m.IsIterationStart ? m.Iteration : null,
            AzDirection    = m.AzDirection,
            AltDirection   = m.AltDirection,
        });
    }

    private void OnIteration(IterationResult r)
    {
        CurrentIteration = r.Iteration;
        InitialAzErrorText    = Dms.Format(r.InitialAzError);
        InitialAltErrorText   = Dms.Format(r.InitialAltError);
        InitialTotalErrorText = Dms.Format(r.InitialTotalError);
        CoeffAzText  = r.AzModel?.Compact() ?? "learning…";
        CoeffAltText = r.CoeffAlt is null ? "learning…" : $"{r.CoeffAlt.Value:F1} st/'";

        // One compact line per correction written to the session log
        string coeffStr = (r.CoeffAz is not null && r.CoeffAlt is not null)
            ? $"  coeff {r.CoeffAz.Value:F0}/{r.CoeffAlt.Value:F0}"
            : "";
        WriteToLog(
            $"  #{r.Iteration}  " +
            $"AZ {Dms.Format(r.AzErrorBefore)}→{Dms.Format(r.AzErrorAfter)} {r.AzDirection}({r.AzSteps}st)  " +
            $"ALT {Dms.Format(r.AltErrorBefore)}→{Dms.Format(r.AltErrorAfter)} {r.AltDirection}({r.AltSteps}st)  " +
            $"×{r.ImprovementFactor:F2}{coeffStr}");
    }

    private void OnLoopCompleted(LoopCompletedArgs args)
    {
        IsRunning  = false;
        SetVizPhase("Idle");
        StatusText = args.Reason switch
        {
            LoopStopReason.Converged     => $"Converged! Final error: {Dms.Format(args.FinalError)} after {args.Iterations} iterations.",
            LoopStopReason.MaxIterations => $"Max iterations reached. Final error: {Dms.Format(args.FinalError)}.",
            LoopStopReason.Error         => $"Error: {args.ErrorMessage}",
            _                            => "Stopped."
        };
        WriteToLog(StatusText);
    }
}
