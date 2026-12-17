# AutoPolarAlign

Hands-off polar alignment for a motorised mount. Three geared stepper motors turn the
mount's azimuth and altitude adjustment screws, and a NINA plugin closes the loop. It
runs the [Three Point Polar Alignment](https://github.com/isbeorn/nina.plugin.polaralignment)
plugin, reads the azimuth and altitude error from each plate solve, and drives the screws
until the error is inside your tolerance. You don't touch the mount.

Built for and tested on a JUWEI-17 mount, but the plugin doesn't care what the mount is.
Anything with push-push azimuth screws and one altitude screw can use it once the motors
are fitted. On the author's rig, runs starting tens of arcminutes out usually finish at
10–25″ total error in 1–5 iterations (2–6 minutes), East or West of the meridian.

> **Safety.** These motors produce about 7 N·m at the screw. They will happily bend a bracket or
> strip a thread if the wiring, direction settings or travel limits are wrong. Test every axis
> with small `JOG` moves and the scope off the mount before the first automatic run, and keep the
> power switch within reach.

## Screenshots

A real run, East preset, from 43′ to 20″ in two iterations and about three minutes. The
AutoPolarAlign dock panel is on the left, with TPPA running beside it.

**Correcting.** TPPA reads 43′ in azimuth and the plugin is pushing: the right screw
(Y) advances against the azimuth peg while the left (X) backs off.

![Correcting a 43′ azimuth error](docs/images/plugin-correcting.png)

**Mid-run.** After the first iteration the error is down to 12′. The Error Trend chart
shows each reading against the alignment levels (dashed lines).

![Mid-run at 12′](docs/images/plugin-mid-run.png)

**Converged.** Total error 20.5″. Both AZ screws are homed onto the peg, and the motors
are released.

![Converged at 20″](docs/images/plugin-converged.png)

## How it works

```
NINA ──► TPPA (plate solves, measures error)
  │            │ error via Advanced API WebSocket
  ▼            ▼
AutoPolarAlign plugin ──USB serial──► Arduino Nano + CNC Shield ──► 3 worm-gear steppers
```

- **Azimuth:** two motors, one each side of the mount's azimuth peg. The pushing screw
  advances while the other backs off. A contact sensor on each screw tip tells the firmware
  when it touches the peg, so the play is taken up before each push.
- **Altitude:** one motor on the altitude screw, with learned backlash compensation for
  direction reversals.
- **The loop** keeps TPPA running and corrects inside each measurement cycle, within error
  bands (*levels*) you set. It learns each axis's steps per arcminute and the altitude
  backlash, and keeps them in `calibration.json` between nights.
- **Worm gears self-lock**, so the motors are released between moves and the mount holds
  position with the power off.

## Hardware

![The printed housing and motors on a JUWEI-17](hardware/images/photo-mount-head-front.jpg)

| Part | Used here |
|---|---|
| Controller | Arduino Nano 3.0 (ATmega328P; CH340 clones are fine) |
| Shield | CNC Shield V4 (Nano version) |
| Drivers | 3× DRV8825, full step (MS1–MS3 low) |
| Motors | 3× NEMA 17 worm-gear stepper, 200:1 (e.g. 5840-42BY, ~7 N·m), run at 12 V |
| AZ contact sensors | Two brass pads on the mount's steel azimuth peg, insulated from it with Kapton, one per AZ push rod. The grounded push rod touches its pad and pulls the input to GND |
| Power | **12 V** supply for the shield (this CNC Shield V4 takes 12 V only). The shield's power line to the Nano is unsoldered, so the Nano runs from USB only and the motor supply stays separate from it |

The printed parts, bought parts and print settings are in [hardware/](hardware/README.md):
STEP files in the repo, STLs on the release page and the Onshape model. They fit a
JUWEI-17. Expect to adapt them to another mount.

### Wiring

| Shield slot / pin | Function |
|---|---|
| X | AZ left screw motor |
| Y | AZ right screw motor |
| Z | ALT motor |
| D11 | AZ left contact (INPUT_PULLUP, LOW = touching) |
| D10 | AZ right contact (INPUT_PULLUP, LOW = touching) |
| D13 | Status LED |

This shield variant has STEP on D5/D6/D7 and DIR on D2/D3/D4. Check `config.h` against
your board.

**Set the DRV8825 current limit before connecting the motors.** Vref = I × 5 × Rs
(Rs = 0.1 Ω), so **0.65 V for a 1.3 A motor**. A wrong Vref is how the first set of drivers
here died.

## Firmware

`src/firmware/AutoPolarAlign/` is an Arduino sketch that needs the
[AccelStepper](https://www.airspayce.com/mikem/arduino/AccelStepper/) library. Flash it
from the Arduino IDE:

- Board **Arduino Nano**. On CH340 clones choose Processor **"ATmega328P (Old
  Bootloader)"**. `avrdude: not in sync: resp=0x41` means the wrong bootloader setting.
- Close the Serial Monitor (and NINA) first. The port must be free.
- Settings (speeds, AZ direction map, ALT up-sign, backlash) live in EEPROM and survive
  re-flashing.

The firmware speaks a line-based ASCII protocol at 115200 baud. `IDENTIFY` answers
`APA:<version>`. The full command set, for testing axes by hand from a serial terminal,
is in [docs/protocol.md](docs/protocol.md).

**After a first flash,** check the directions with small moves: `JOG X 200`, `JOG Y 200`,
`JOG Z 200`, then `MOVE AZ L 200` and `MOVE ALT UP 200`. Fix them with `SET ALT_UP_SIGN` and
the AZ map until `MOVE AZ L` moves the polar axis the way TPPA calls "left".

## NINA plugin

Requirements:

- [N.I.N.A.](https://nighttime-imaging.eu/) 3.x
- **Three Point Polar Alignment** plugin
- **Advanced API** plugin (ninaAPI) with its WebSocket server enabled (default port 1888)

Install: build the plugin (below) or take the DLL from a release, and put
`AutoPolarAlign.NinaPlugin.dll` in `%LocalAppData%\NINA\Plugins\3.0.0\AutoPolarAlign\`. Restart
NINA, then:

1. **Options → Plugins → AutoPolarAlign:** choose the COM port. It connects automatically
   at NINA start and after a re-plug.
2. Set the TPPA exposure, filter and starting point, and the alignment levels. Save them
   as presets (e.g. *East*, *West*).
3. Run from the **AutoPolarAlign** dock panel in Imaging, or add the **AutoPolarAlign**
   instruction to a sequence. The instruction checks the controller, camera, mount, TPPA and
   Advanced API are all present before it runs.

Settings, learned calibration, presets and session logs are kept in
`%LocalAppData%\NINA\AutoPolarAlign\`.

### Building

```powershell
git clone --recurse-submodules https://github.com/fess9999/AutoPolarAlign
dotnet build -c Release src\nina-plugin\AutoPolarAlign.NinaPlugin\AutoPolarAlign.NinaPlugin.csproj
dotnet test  -c Release src\nina-plugin\AutoPolarAlign.Tests\AutoPolarAlign.Tests.csproj -p:SkipDeploy=true
```

- Needs the .NET 8 SDK and NINA installed at the default path. The build references NINA's
  DLLs from there; point `-p:NINARoot=<folder>` elsewhere if needed.
- A build copies the DLL into your local NINA plugin folder. `-p:SkipDeploy=true` turns
  that off, and you need it while NINA is running.
- Shared serial and persistence code comes from the
  [AstroCore](https://github.com/fess9999/AstroCore) submodule. Copying to a separate
  imaging PC is opt-in, see its README.
- Tests run against a temp folder and never touch your real settings.

## Repository layout

| Path | What |
|---|---|
| `src/firmware/AutoPolarAlign/` | Arduino firmware |
| `src/firmware/PinTest/` | Wiring check sketch |
| `src/nina-plugin/AutoPolarAlign.NinaPlugin/` | NINA plugin (.NET 8, WPF) |
| `src/nina-plugin/AutoPolarAlign.Tests/` | xUnit tests |
| `external/AstroCore/` | Shared code (submodule) |
| `hardware/` | Printed parts (STEP), renders, bill of materials |
| `docs/` | The serial protocol and screenshots |
| `tools/push-analysis/` | Python scripts used to analyse session logs |

## Licence

- NINA plugin, tools and docs: **MIT**, see [LICENSE](LICENSE).
- Firmware (`src/firmware/`): **GPL-3.0-or-later**, see [src/firmware/LICENSE](src/firmware/LICENSE),
  because it links AccelStepper (GPL-3.0).
- Hardware design files (`hardware/`, the STLs and the Onshape model): **CERN-OHL-S-2.0**, see
  [hardware/LICENSE](hardware/LICENSE).
