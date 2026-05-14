using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.IO.Ports;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tpaa;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.ViewModel;

namespace AutoPolarAlign.NinaPlugin.Dockable;

[Export(typeof(NINA.Equipment.Interfaces.ViewModel.IDockableVM))]
public sealed class AutoPolarAlignVM : DockableVM
{
    // ── Sub-systems ───────────────────────────────────────────────────────────
    public PluginSettings Settings { get; } = PluginSettings.Load();
    private readonly ApaSerial     _serial = new();
    private TpaaWsClient? _tpaa;
    private AlignmentLoop? _loop;
    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource  _connectionCts = new();

    // ── Observable state ──────────────────────────────────────────────────────
    private bool _isConnected;
    public bool IsConnected
    {
        get => _isConnected;
        set { _isConnected = value; RaisePropertyChanged(); }
    }

    private string _connectionStatus = "Disconnected";
    public string ConnectionStatus
    {
        get => _connectionStatus;
        set { _connectionStatus = value; RaisePropertyChanged(); }
    }

    private string _statusText = "Waiting for connection…";
    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; RaisePropertyChanged(); }
    }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        set { _isRunning = value; RaisePropertyChanged(); }
    }

    private int _currentIteration;
    public int CurrentIteration
    {
        get => _currentIteration;
        set { _currentIteration = value; RaisePropertyChanged(); }
    }

    private double _azError;
    public double AzError
    {
        get => _azError;
        set { _azError = value; RaisePropertyChanged(); }
    }

    private double _altError;
    public double AltError
    {
        get => _altError;
        set { _altError = value; RaisePropertyChanged(); }
    }

    private double _totalError;
    public double TotalError
    {
        get => _totalError;
        set { _totalError = value; RaisePropertyChanged(); }
    }

    private string _coeffAzText = "learning…";
    public string CoeffAzText
    {
        get => _coeffAzText;
        set { _coeffAzText = value; RaisePropertyChanged(); }
    }

    private string _coeffAltText = "learning…";
    public string CoeffAltText
    {
        get => _coeffAltText;
        set { _coeffAltText = value; RaisePropertyChanged(); }
    }

    public ObservableCollection<string> IterationLog   { get; } = new();
    public ObservableCollection<string> AvailablePorts { get; } = new();

    // ── Commands ──────────────────────────────────────────────────────────────
    public ICommand StartCommand        { get; }
    public ICommand StopCommand         { get; }
    public ICommand RefreshPortsCommand { get; }
    public ICommand JogXPlusCommand     { get; }
    public ICommand JogXMinusCommand    { get; }
    public ICommand JogYPlusCommand     { get; }
    public ICommand JogYMinusCommand    { get; }
    public ICommand JogZPlusCommand     { get; }
    public ICommand JogZMinusCommand    { get; }
    public ICommand SaveConfigCommand   { get; }
    public ICommand SaveSettingsCommand { get; }

    [ImportingConstructor]
    public AutoPolarAlignVM(IProfileService profileService) : base(profileService)
    {
        Title = "Auto Polar Align";

        var pg = PathGeometry.CreateFromGeometry(Geometry.Parse(Plugin.IconPathData));
        pg.FillRule = FillRule.EvenOdd;
        pg.Freeze();
        var gg = new GeometryGroup();
        gg.Children.Add(pg);
        gg.Freeze();
        ImageGeometry = gg;

        StartCommand        = new AsyncRelayCommand(StartLoopAsync, () => IsConnected && !IsRunning);
        StopCommand         = new RelayCommand(StopLoop,            () => IsRunning);
        RefreshPortsCommand = new RelayCommand(RefreshPorts);

        JogXPlusCommand   = new AsyncRelayCommand(() => JogAsync("X", +1));
        JogXMinusCommand  = new AsyncRelayCommand(() => JogAsync("X", -1));
        JogYPlusCommand   = new AsyncRelayCommand(() => JogAsync("Y", +1));
        JogYMinusCommand  = new AsyncRelayCommand(() => JogAsync("Y", -1));
        JogZPlusCommand   = new AsyncRelayCommand(() => JogAsync("Z", +1));
        JogZMinusCommand  = new AsyncRelayCommand(() => JogAsync("Z", -1));
        SaveConfigCommand   = new AsyncRelayCommand(SaveArduinoConfigAsync);
        SaveSettingsCommand = new RelayCommand(Settings.Save);

        _serial.UnexpectedDisconnect += OnUnexpectedDisconnect;
        Settings.PropertyChanged     += OnSettingsChanged;

        RefreshPorts();

        // Auto-connect on startup.
        _ = ConnectionLoopAsync(_connectionCts.Token);
    }

    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var p in SerialPort.GetPortNames()) AvailablePorts.Add(p);
    }

    // ── Connection management ─────────────────────────────────────────────────

    /// <summary>
    /// Runs for the lifetime of the plugin: connects on startup, reconnects after drops.
    /// Retries every 5 s until successful, then idles.
    /// </summary>
    private async Task ConnectionLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!IsConnected && !string.IsNullOrWhiteSpace(Settings.ComPort))
            {
                await TryConnectAsync(ct);
            }
            try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task TryConnectAsync(CancellationToken ct)
    {
        ConnectionStatus = $"Connecting {Settings.ComPort}…";
        try
        {
            bool ok = await _serial.ConnectAsync(Settings.ComPort, ct);
            if (!ok)
            {
                ConnectionStatus = "IDENTIFY failed";
                return;
            }

            var cfg    = await _serial.QueryAsync("GET CONFIG", ct);
            int azMapX = ParseAzMapX(cfg);

            _tpaa = new TpaaWsClient(Settings);
            _loop = new AlignmentLoop(_serial, _tpaa, Settings) { AzMapX = azMapX };
            _loop.IterationCompleted += OnIteration;
            _loop.LoopCompleted      += OnLoopCompleted;
            _loop.StatusChanged      += s => StatusText = s;

            IsConnected      = true;
            ConnectionStatus = $"Connected — {Settings.ComPort}";
            StatusText       = "Ready.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            IsConnected      = false;
            ConnectionStatus = $"Retrying…";
            StatusText       = $"Connect error: {ex.Message}";
        }
    }

    private void OnUnexpectedDisconnect()
    {
        IsConnected      = false;
        ConnectionStatus = "Disconnected — reconnecting…";
        StatusText       = "Port closed unexpectedly. Will retry.";
        _loop            = null;
        _ = (_tpaa?.DisposeAsync());
        _tpaa            = null;
        // ConnectionLoopAsync is already running and will retry on the next 5 s tick.
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PluginSettings.ComPort)) return;
        // Port changed by user — drop current connection and reconnect immediately.
        _serial.Disconnect();
        IsConnected      = false;
        ConnectionStatus = "Port changed — reconnecting…";
        _loop            = null;
        _ = (_tpaa?.DisposeAsync());
        _tpaa            = null;
        _ = TryConnectAsync(_connectionCts.Token);
    }

    // ── Alignment loop ────────────────────────────────────────────────────────

    private async Task StartLoopAsync()
    {
        if (_loop is null) return;
        _loop.ResetCoefficients();
        _loopCts         = new CancellationTokenSource();
        IsRunning        = true;
        CurrentIteration = 0;
        IterationLog.Clear();
        CoeffAzText  = "learning…";
        CoeffAltText = "learning…";

        try
        {
            await _tpaa!.ConnectAsync(_loopCts.Token);
            await _loop.RunAsync(_loopCts.Token);
        }
        catch (OperationCanceledException) { StatusText = "Stopped."; }
        catch (Exception ex)               { StatusText = $"Error: {ex.Message}"; }
        finally                            { IsRunning = false; }
    }

    private void StopLoop()
    {
        _loopCts?.Cancel();
        _ = _tpaa?.StopAsync();
        _ = _serial.SendRawAsync("STOP");
    }

    // ── Jog ───────────────────────────────────────────────────────────────────

    private async Task JogAsync(string axis, int sign)
    {
        if (!IsConnected) return;
        long steps = sign * Settings.ProbeSteps;
        await _serial.SendRawAsync($"JOG {axis} {steps}");
    }

    private async Task SaveArduinoConfigAsync()
    {
        if (!IsConnected) return;
        await _serial.SendRawAsync("SET AZ_MAP +1 -1");
        StatusText = "Config saved to Arduino.";
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void OnIteration(IterationResult r)
    {
        CurrentIteration = r.Iteration;
        TotalError       = r.ErrorAfter;
        CoeffAzText  = r.CoeffAz  is null ? "learning…" : $"{r.CoeffAz.Value:F1} steps/arcmin";
        CoeffAltText = r.CoeffAlt is null ? "learning…" : $"{r.CoeffAlt.Value:F1} steps/arcmin";
        IterationLog.Add($"#{r.Iteration}  {r.ErrorBefore:F2} -> {r.ErrorAfter:F2} arcmin  x{r.ImprovementFactor:F1}");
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
        IterationLog.Add(StatusText);
    }

    private static int ParseAzMapX(string config)
    {
        var idx = config.IndexOf("AZ_MAP:", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return 1;
        return config[(idx + 7)..].TrimStart().StartsWith("-") ? -1 : 1;
    }
}
