# AutoPolarAlign

> Instructions for an AI coding assistant (Claude Code): project layout, build and deploy commands.
> Building the hardware? Start at [README.md](README.md).

## Memory (maintainer only)

**Skip this section if `.claude/memory/` does not exist**, which is the case in any public
clone. It is the maintainer's private dev memory (its own git repo, gitignored here).

If it exists, load it at the start of every session, and commit and push memory changes in
that repo (`git -C .claude/memory`), never in this one:

1. Read `.claude/memory/MEMORY.md` for the index.
2. Read any memory files relevant to the current task.

Key memory files:
- `.claude/memory/project_autopolaralign.md` — hardware, firmware, serial protocol, plugin architecture, persistence, live run history
- `.claude/memory/algorithm_alignment_loop.md` — the alignment algorithm branch by branch + coverage gaps
- `.claude/memory/test_cases_alignment_loop.md` — unit test catalogue

---

## Project structure

```
AutoPolarAlign\                            (repo root)
├── CLAUDE.md                              ← you are here
├── .claude\memory\                        ← maintainer's private memory (gitignored; absent in public clones)
├── docs\                                  ← plugin.md (user guide), protocol.md (serial protocol); design notes are private (.claude\memory\docs\)
├── external\AstroCore\                    ← git submodule: shared C# source + NINA build props
├── hardware\                              ← printed parts: step\ (AP242), images\, README (BOM), LICENSE (CERN-OHL-S-2.0);
│                                            STLs only as a Release zip; source = Onshape "Polar Alignment" v1.2
│
└── src\
    ├── firmware\AutoPolarAlign\           ← Arduino sketch (flash via Arduino IDE)
    │   ├── AutoPolarAlign.ino             Main entry point, loop(), serial dispatch
    │   ├── config.h                       Pin assignments, defaults (DEFAULT_SPEED etc.)
    │   ├── motion_tracker.cpp/.h          Three motion slots: gAzDir, gMove, gHomeAz
    │   ├── motors.cpp/.h                  motorsInit() / motorsEnable() / motorsRelease()
    │   ├── serial_parser.cpp/.h           Command parsing, ACK/DONE/ERROR responses
    │   ├── touch.cpp/.h                   Debounced contact sensors D11/D10 → TOUCH L/R events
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
            ├── AlignmentLoopTests.cs      AlignmentLoop tests (suite total 166, all passing)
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
After a fresh clone run `git submodule update --init`. Change shared code in your own AstroCore
checkout (a clone of that repo, not the submodule folder), push it, then bump the submodule here. The firmware does not use AstroCore's Arduino library (yet).

```powershell
# Build plugin + auto-deploy DLL to NINA
dotnet build -c Release src\nina-plugin\AutoPolarAlign.NinaPlugin\AutoPolarAlign.NinaPlugin.csproj

# Run all tests (building the test project builds the plugin too, so skip both deploys)
dotnet test -c Release src\nina-plugin\AutoPolarAlign.Tests\AutoPolarAlign.Tests.csproj -p:SkipDeploy=true -p:SkipRemoteDeploy=true

# Compile without deploying to the imaging PC (required while NINA is running there —
# -p:SkipDeploy=true only suppresses the LOCAL copy, the two remote ones need this flag)
dotnet build -c Release src\nina-plugin\AutoPolarAlign.NinaPlugin\AutoPolarAlign.NinaPlugin.csproj -p:SkipRemoteDeploy=true
```

Plugin deploy target: `%LocalAppData%\NINA\Plugins\3.0.0\AutoPolarAlign\`, plus two copies on the
imaging PC (staging share + its real NINA plugin folder). Those are opt-in, configured per machine
in `%LocalAppData%\AstroCore\deploy.props` outside the repo (AstroCore README, "Remote deploy").

Plugin data (both machines): `%LocalAppData%\NINA\AutoPolarAlign\` — `settings.json`,
`calibration.json` (learned coefficients + ALT backlash, written separately), `Presets\`, `logs\`.
The test suite sets `AUTOPOLARALIGN_DATA_DIR` to a temp folder (`TestDataDir.cs`), so it never
touches the real files.

Licences: plugin/tools/docs MIT (`LICENSE`), firmware GPL-3.0-or-later (`src/firmware/LICENSE`,
because of AccelStepper), hardware CERN-OHL-S-2.0 (`hardware/LICENSE`). The serial protocol
(`protocol.md`) is in `docs/`. The design notes (`alg2.md` = live loop spec, `alg.md`, `proposal.txt`,
`motor-viz-prototype.html`) are private: `.claude/memory/docs/`.

Firmware: flash `src\firmware\AutoPolarAlign\AutoPolarAlign.ino` via Arduino IDE to the Arduino Nano on the CNC Shield.
