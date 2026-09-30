using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AstroCore.Wpf;

namespace AutoPolarAlign.NinaPlugin.Settings;

/// <summary>
/// Shared preset management — backs both the Operate page's quick selector and the
/// Plugin Options page's full save/load/delete management. Singleton so both surfaces
/// observe the same Names/SelectedPreset state.
/// </summary>
public sealed class PresetsController : INotifyPropertyChanged
{
    public static PresetsController Instance { get; } = new();

    // "(Default)" is the sentinel name for the implicit settings.json baseline —
    // always shown first in the dropdown, cannot be saved/deleted as a file.
    public const string DefaultPresetName = "(Default)";

    public ObservableCollection<string> Names { get; } = new();

    private string? _selectedPreset = DefaultPresetName;
    public string? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            _selectedPreset = value;
            RaisePropertyChanged();
            PresetName = (value != null && value != DefaultPresetName) ? value : "";
        }
    }

    private string _presetName = "";
    public string PresetName { get => _presetName; set => Set(ref _presetName, value); }

    public ICommand SaveCommand    { get; }
    public ICommand LoadCommand    { get; }
    public ICommand DeleteCommand  { get; }
    public ICommand RefreshCommand { get; }

    /// <summary>Informational messages for hosts that keep an activity log (e.g. the Operate page).</summary>
    public event Action<string>? Logged;

    private PresetsController()
    {
        SaveCommand = new RelayCommand(Save,
            () => !string.IsNullOrWhiteSpace(PresetName) && PresetName.Trim() != DefaultPresetName);
        LoadCommand = new RelayCommand(Load,
            () => SelectedPreset != null && SelectedPreset != DefaultPresetName);
        DeleteCommand = new RelayCommand(Delete,
            () => SelectedPreset != null && SelectedPreset != DefaultPresetName);
        RefreshCommand = new RelayCommand(Refresh);

        Refresh();
    }

    private void Refresh()
    {
        var prev = SelectedPreset;
        Names.Clear();
        Names.Add(DefaultPresetName);
        foreach (var n in PresetManager.GetNames()) Names.Add(n);
        SelectedPreset = (prev != null && Names.Contains(prev)) ? prev : DefaultPresetName;
    }

    private void Save()
    {
        var name = PresetName.Trim();
        if (string.IsNullOrEmpty(name) || name == DefaultPresetName) return;
        PresetManager.Save(AlignPreset.From(name, PluginSettings.Instance));
        Logged?.Invoke($"Preset '{name}' saved.");
        Refresh();
        SelectedPreset = name;
    }

    private void Load()
    {
        if (SelectedPreset is null or DefaultPresetName) return;
        var preset = PresetManager.Load(SelectedPreset);
        if (preset is null) { Logged?.Invoke($"Preset '{SelectedPreset}' not found on disk."); return; }
        preset.ApplyTo(PluginSettings.Instance);
        Logged?.Invoke($"Preset '{SelectedPreset}' loaded.");
    }

    private void Delete()
    {
        if (SelectedPreset is null or DefaultPresetName) return;
        var name = SelectedPreset;
        PresetManager.Delete(name);
        Logged?.Invoke($"Preset '{name}' deleted.");
        Refresh();
    }

    // ── INotifyPropertyChanged ────────────────────────────────────────────────
    public event PropertyChangedEventHandler? PropertyChanged;

    private void RaisePropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        RaisePropertyChanged(name);
    }
}
