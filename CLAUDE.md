# AutoPolarAlign

## Memory

Project memory lives in `.claude/memory/`. Load it at the start of every session:

1. Read `.claude/memory/MEMORY.md` for the index.
2. Read any memory files relevant to the current task.

Key memory files:
- `.claude/memory/project_autopolaralign.md` — hardware, firmware, serial protocol, plugin architecture, persistence, live run history
- `.claude/memory/algorithm_alignment_loop.md` — the alignment algorithm branch by branch + coverage gaps
- `.claude/memory/test_cases_alignment_loop.md` — unit test catalogue (43 tests, all passing)

---

## Project structure

```
AutoPolarAlign\
├── CLAUDE.md                              ← you are here
├── .claude\memory\                        ← session memory (load at start)
├── external\AstroCore\                    ← git submodule: shared C# source + NINA build props
│
└── src\
    ├── firmware\AutoPolarAlign\           ← Arduino sketch (flash via Arduino IDE)
    │   ├── AutoPolarAlign.ino             Main entry point, loop(), serial dispatch
    │   ├── config.h                       Pin assignments, defaults (DEFAULT_SPEED etc.)
    │   ├── motion_tracker.cpp/.h          Three motion slots: gAzDir, gMove, gHomeAz
    │   ├── motors.cpp/.h                  motorsInit() / motorsEnable() / motorsRelease()
    │   ├── serial_parser.cpp/.h           Command parsing, ACK/DONE/ERROR responses
    │   ├── touch.cpp/.h                   Debounced contact sensors A0/A1 → TOUCH L/R events
    │   ├── eeprom_config.cpp/.h           EEPROM persistence (MAGIC 0xA185)
    │   ├── led_fsm.cpp/.h                 LED state machine
    │   └── tmc_config.cpp/.h             TMC2208 driver config (not active — using DRV8825)
    │
    └── nina-plugin\
        ├── AutoPolarAlign.NinaPlugin\     NINA plugin (.NET 8 / WPF)
        │   ├── AutoPolarAlign.NinaPlugin.csproj
        │   ├── Plugin.cs                  NINA plugin entry point, DI registration
        │   │
        │   ├── Alignment\
        │   │   └── AlignmentLoop.cs       Core state machine — probe, inner/outer loops,
        │   │                              ConvergenceN gate, backlash detection, HOME AZ
        │   │
        │   ├── Hardware\
        │   │   ├── IApaSerial.cs          Interface: MoveAzAsync, MoveAltAsync,
        │   │   │                          MoveBothAsync, SeekAsync, HomeAzAsync, SendAsync
        │   │   ├── ApaSerial.cs           APA protocol on AstroCore's LineSerialPort (USB COM port)
        │   │   └── ApaConnection.cs       Plugin-level singleton: the one ApaSerial + AstroCore's
        │   │                              SerialConnection (auto-connect, reconnect, Scan); started in
        │   │                              Plugin.Initialize, shown on Options page + dock panel
        │   │
        │   ├── Tppa\
        │   │   ├── ITppaClient.cs         Interface: RunOneAlignmentAsync
        │   │   ├── TppaModels.cs          TppaResult, TppaStartRequest
        │   │   └── TppaWsClient.cs        Real client: ninaAPI WebSocket v2
        │   │                              ws://localhost:1888/v2/tppa
        │   │
        │   ├── Settings\
        │   │   ├── PluginSettings.cs     All tunable params: floor, ceiling, aggressiveness,
        │   │   │                         damper, probeSteps, TPPA imaging, etc.
        │   │   │                         → %LocalAppData%\NINA\AutoPolarAlign\settings.json
        │   │   ├── CalibrationStore.cs   Learned state only (AZ/ALT coefficient buffers, ALT
        │   │   │                         backlash) → calibration.json in the same folder,
        │   │   │                         written independently of settings.json
        │   │   ├── ApaFiles.cs           The plugin's data folder as an AstroCore JsonFile
        │   │   │                         (atomic write / .tmp recovery / persistence log)
        │   │   ├── AlignPreset.cs        Named parameter set (East, West, …)
        │   │   └── PresetManager.cs      Preset file I/O → Presets\<name>.json
        │   │
        │   ├── Dockable\
        │   │   ├── AutoPolarAlignVM.cs    Main ViewModel — runs AlignmentLoop, exposes UI state
        │   │   ├── AutoPolarAlignView.xaml WPF dock panel (start/stop, status log, settings)
        │   │   ├── AutoPolarAlignView.xaml.cs  Code-behind
        │   │   ├── DataTemplates.xaml     Resource dictionary
        │   │   └── DataTemplates.xaml.cs  Code-behind
        │   │
        │   └── Sequencer\
        │       ├── AutoPolarAlignSequenceItem.cs   NINA sequence instruction wrapper
        │       ├── AutoPolarAlignSequenceItemView.xaml
        │       └── AutoPolarAlignSequenceItemView.xaml.cs
        │
        └── AutoPolarAlign.Tests\          xUnit test project (.NET 8)
            ├── AutoPolarAlign.Tests.csproj
            ├── AlignmentLoopTests.cs      34 tests covering AlignmentLoop (all passing)
            ├── PluginSettingsPersistenceTests.cs
            │                              9 tests: settings/calibration file split, migration,
            │                              anti-clobber guard, .tmp recovery
            └── Fakes\
                ├── FakeApaSerial.cs       In-memory IApaSerial; tracks move counts,
                │                          HomeAzCalls, SentCommands
                └── SequentialTppaClient.cs  Returns pre-programmed TppaResults in order
```

---

## Build & deploy

The plugin builds against the **AstroCore** submodule (`external\AstroCore`, github.com/fess9999/AstroCore),
shared with CloudSensor. Its C# (`LineSerialPort`, `JsonFile`, `RelayCommand`) is compiled *into* this
DLL as source — never a separate AstroCore.dll, since NINA loads every plugin into one process. The NINA
references and all three deploy targets come from its `build\NinaPlugin.props` / `.targets`.
After a fresh clone run `git submodule update --init`. Change shared code in `<your AstroCore clone>`, then
bump the submodule here. The firmware does not use AstroCore's Arduino library (yet).

```powershell
# Build plugin + auto-deploy DLL to NINA
dotnet build -c Release src\nina-plugin\AutoPolarAlign.NinaPlugin\AutoPolarAlign.NinaPlugin.csproj

# Run all tests
dotnet test -c Release src\nina-plugin\AutoPolarAlign.Tests\AutoPolarAlign.Tests.csproj

# Compile/test without deploying anywhere (required while NINA is running on IMAGINGPC —
# -p:SkipDeploy=true only suppresses the LOCAL copy, the two remote ones need this flag)
dotnet build -c Release src\nina-plugin\AutoPolarAlign.NinaPlugin\AutoPolarAlign.NinaPlugin.csproj -p:SkipRemoteDeploy=true
```

Plugin deploy target: `%LocalAppData%\NINA\Plugins\3.0.0\AutoPolarAlign\`, plus two IMAGINGPC
shares (staging + its real NINA plugin folder).

Plugin data (both machines): `%LocalAppData%\NINA\AutoPolarAlign\` — `settings.json`,
`calibration.json` (learned coefficients + ALT backlash, written separately), `Presets\`, `logs\`.
Note the test suite drives those real paths, so running it overwrites the dev machine's own
`settings.json` / `calibration.json` with test values.

Firmware: flash `src\firmware\AutoPolarAlign\AutoPolarAlign.ino` via Arduino IDE to the Arduino Nano on the CNC Shield.
