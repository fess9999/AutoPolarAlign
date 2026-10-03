using System.ComponentModel;
using AstroCore.Serial;
using AutoPolarAlign.NinaPlugin.Settings;

namespace AutoPolarAlign.NinaPlugin.Hardware;

/// <summary>
/// The plugin's one link to the controller, shared by the Options page (port, Connect,
/// Disconnect, Scan, AutoConnect), the dock panel (status, Start gating) and the sequencer item.
/// It lives at plugin level, not in the dock panel, so it connects at NINA start
/// (<see cref="Plugin.Initialize"/>) whether or not the panel is ever opened.
/// </summary>
public sealed class ApaConnection
{
    private static readonly Lazy<ApaConnection> _instance = new(() => new ApaConnection(PluginSettings.Instance));
    public static ApaConnection Instance => _instance.Value;

    private readonly PluginSettings _settings;

    public ApaSerial        Serial     { get; } = new();
    public SerialConnection Connection { get; }

    private ApaConnection(PluginSettings settings)
    {
        _settings  = settings;
        Connection = new SerialConnection(Serial, "APA")
        {
            PortName    = settings.ComPort,
            AutoConnect = settings.AutoConnect,
        };

        // Settings ↔ connection, both ways: the Options page edits the settings, and a Scan
        // that finds the controller elsewhere moves the connection's port.
        settings.PropertyChanged   += OnSettingsChanged;
        Connection.PropertyChanged += OnConnectionChanged;
    }

    public void Start() => Connection.Start();

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PluginSettings.ComPort):     Connection.PortName    = _settings.ComPort;     break;
            case nameof(PluginSettings.AutoConnect): Connection.AutoConnect = _settings.AutoConnect; break;
        }
    }

    private void OnConnectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SerialConnection.PortName) &&
            !string.Equals(_settings.ComPort, Connection.PortName, StringComparison.OrdinalIgnoreCase))
            _settings.ComPort = Connection.PortName;   // Set() saves settings.json
    }
}
