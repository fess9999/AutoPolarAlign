using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.ComponentModel.Composition;
using System.IO.Ports;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tpaa;
using NINA.Core.Model;
using NINA.Equipment.Interfaces.ViewModel;

namespace AutoPolarAlign.NinaPlugin.Dockable;

[Export(typeof(IDockableVM))]
public sealed class AutoPolarAlignVM : INotifyPropertyChanged, IDockableVM
{
    // ── IDockableVM implementation ────────────────────────────────────────────
    private string _title = "Auto Polar Align";
    public string Title { get => _title; set => Set(ref _title, value); }

    private bool _isSizeable = true;
    public bool IsSizeable { get => _isSizeable; set => Set(ref _isSizeable, value); }

    private bool _canClose = true;
    public bool CanClose { get => _canClose; set => Set(ref _canClose, value); }

    private string _contentId = "AutoPolarAlignVM";
    public string ContentId { get => _contentId; set => Set(ref _contentId, value); }

    private bool _isVisible = true;
    public bool IsVisible { get => _isVisible; set => Set(ref _isVisible, value); }

    private bool _isClosed;
    public bool IsClosed { get => _isClosed; set => Set(ref _isClosed, value); }

    private object? _anchor;
    public object? Anchor { get => _anchor; set => Set(ref _anchor, value); }

    private ApplicationStatus? _applicationStatus;
    public ApplicationStatus? ApplicationStatus
    {
        get => _applicationStatus;
        set => Set(ref _applicationStatus, value);
    }

    private bool _hasSettings;
    public bool HasSettings { get => _hasSettings; set => Set(ref _hasSettings, value); }

    private bool _isTool;
    public bool IsTool { get => _isTool; set => Set(ref _isTool, value); }

    private GeometryGroup? _imageGeometry;
    public GeometryGroup? ImageGeometry { get => _imageGeometry; set => Set(ref _imageGeometry, value); }

    public ICommand HideCommand { get; }

    public void Hide(object o) { IsVisible = false; IsClosed = true; }

    // ── Sub-systems ───────────────────────────────────────────────────────────
    public PluginSettings Settings { get; } = PluginSettings.Load();
    private ApaSerial     _serial  = new();
    private TpaaWsClient? _tpaa;
    private AlignmentLoop? _loop;
    private CancellationTokenSource? _loopCts;

    // ── Observable state ──────────────────────────────────────────────────────
    private bool _isConnected;
    public bool IsConnected { get => _isConnected; set => Set(ref _isConnected, value); }

    private string _statusText = "Disconnected.";
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }

    private int _currentIteration;
    public int CurrentIteration { get => _currentIteration; set => Set(ref _currentIteration, value); }

    private double _azError;
    public double AzError { get => _azError; set => Set(ref _azError, value); }

    private double _altError;
    public double AltError { get => _altError; set => Set(ref _altError, value); }

    private double _totalError;
    public double TotalError { get => _totalError; set => Set(ref _totalError, value); }

    private string _coeffAzText = "learning…";
    public string CoeffAzText { get => _coeffAzText; set => Set(ref _coeffAzText, value); }

    private string _coeffAltText = "learning…";
    public string CoeffAltText { get => _coeffAltText; set => Set(ref _coeffAltText, value); }

    public ObservableCollection<string> IterationLog { get; } = new();
    public ObservableCollection<string> AvailablePorts { get; } = new();

    // ── Commands ──────────────────────────────────────────────────────────────
    public ICommand ConnectCommand      { get; }
    public ICommand DisconnectCommand   { get; }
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

    public AutoPolarAlignVM()
    {
        HideCommand = new RelayCommand(() => Hide(this));
        // Set panel icon — same geometry as the sequence item.
        // ImageGeometry is GeometryGroup per IDockableVM — wrap the PathGeometry.
        if (Application.Current?.Resources[Plugin.IconKey] is PathGeometry pg)
        {
            var gg = new GeometryGroup();
            gg.Children.Add(pg);
            ImageGeometry = gg;
        }

        ConnectCommand      = new AsyncRelayCommand(ConnectAsync,   () => !IsConnected);
        DisconnectCommand   = new RelayCommand(Disconnect,          () => IsConnected);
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

        RefreshPorts();
    }

    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var p in SerialPort.GetPortNames()) AvailablePorts.Add(p);
    }

    // ── Connect ───────────────────────────────────────────────────────────────
    private async Task ConnectAsync()
    {
        StatusText = $"Connecting to {Settings.ComPort}…";
        try
        {
            bool ok = await _serial.ConnectAsync(Settings.ComPort);
            if (!ok) { StatusText = "IDENTIFY failed — wrong port?"; return; }

            var cfg    = await _serial.QueryAsync("GET CONFIG");
            int azMapX = ParseAzMapX(cfg);

            _tpaa = new TpaaWsClient(Settings);
            _loop = new AlignmentLoop(_serial, _tpaa, Settings) { AzMapX = azMapX };
            _loop.IterationCompleted += OnIteration;
            _loop.LoopCompleted      += OnLoopCompleted;
            _loop.StatusChanged      += s => StatusText = s;

            IsConnected = true;
            StatusText  = "Connected.";
        }
        catch (Exception ex)
        {
            StatusText = $"Connect failed: {ex.Message}";
        }
    }

    private void Disconnect()
    {
        StopLoop();
        _serial.Disconnect();
        _ = (_tpaa?.DisposeAsync());
        _tpaa = null;
        _loop = null;
        IsConnected = false;
        StatusText  = "Disconnected.";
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

    // ── Arduino config save ───────────────────────────────────────────────────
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

    // ── INotifyPropertyChanged ────────────────────────────────────────────────
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
