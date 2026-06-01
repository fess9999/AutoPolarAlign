# AutoPolarAlign

## Memory

Project memory lives in `.claude/memory/`. Load it at the start of every session:

1. Read `.claude/memory/MEMORY.md` for the index.
2. Read any memory files relevant to the current task.

Key memory files:
- `.claude/memory/project_autopolaralign.md` — hardware, firmware, serial protocol, plugin architecture, live run history
- `.claude/memory/test_cases_alignment_loop.md` — unit test catalogue (27 tests, all passing)

---

## Project structure

```
AutoPolarAlign\
├── CLAUDE.md                              ← you are here
├── .claude\memory\                        ← session memory (load at start)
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
        │   ├── RelayCommands.cs           ICommand helpers for WPF bindings
        │   │
        │   ├── Alignment\
        │   │   └── AlignmentLoop.cs       Core state machine — probe, inner/outer loops,
        │   │                              ConvergenceN gate, backlash detection, HOME AZ
        │   │
        │   ├── Hardware\
        │   │   ├── IApaSerial.cs          Interface: MoveAzAsync, MoveAltAsync,
        │   │   │                          MoveBothAsync, SeekAsync, HomeAzAsync, SendAsync
        │   │   └── ApaSerial.cs           Real serial implementation (USB COM port)
        │   │
        │   ├── Tppa\
        │   │   ├── ITppaClient.cs         Interface: RunOneAlignmentAsync
        │   │   ├── TppaModels.cs          TppaResult, TppaStartRequest
        │   │   ├── TppaWsClient.cs        Real client: ninaAPI WebSocket v2
        │   │   │                          ws://localhost:1888/v2/tppa
        │   │   └── TppaSimulator.cs       Sim client: uses real motor positions +
        │   │                              simulated plate-solve (for testing without sky)
        │   │
        │   ├── Settings\
        │   │   └── PluginSettings.cs      All tunable params: threshold, noiseFloor,
        │   │                              convergenceN, probeSteps, correctionFactor, etc.
        │   │                              JSON-persisted to %LocalAppData%\NINA\AutoPolarAlign\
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
            ├── AlignmentLoopTests.cs      35 tests covering AlignmentLoop (all passing)
            ├── TppaSimulatorTests.cs      Tests for TppaSimulator
            └── Fakes\
                ├── FakeApaSerial.cs       In-memory IApaSerial; tracks move counts,
                │                          HomeAzCalls, SentCommands
                └── SequentialTppaClient.cs  Returns pre-programmed TppaResults in order
```

---

## Build & deploy

```powershell
# Build plugin + auto-deploy DLL to NINA
dotnet build -c Release src\nina-plugin\AutoPolarAlign.NinaPlugin\AutoPolarAlign.NinaPlugin.csproj

# Run all tests
dotnet test -c Release src\nina-plugin\AutoPolarAlign.Tests\AutoPolarAlign.Tests.csproj
```

Plugin deploy target: `%LocalAppData%\NINA\Plugins\3.0.0\AutoPolarAlign\`

Firmware: flash `src\firmware\AutoPolarAlign\AutoPolarAlign.ino` via Arduino IDE to the Arduino Nano on the CNC Shield.
