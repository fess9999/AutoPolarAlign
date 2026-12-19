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
> strip a thread if the wiring, the direction settings or the travel limits (`MAX_APPROACH` in
> the firmware, **Max steps** in the plugin) are wrong. Do [First setup](#first-setup) steps 1–5
> with small jogs and the scope off the mount; only step 6 needs the scope on and a clear sky.
> Keep the power switch within reach.

## Screenshots

A real run, East preset, from 43′ to 20″ in two iterations and about three minutes. The
AutoPolarAlign dock panel is on the left, with TPPA running beside it.

The whole run in one minute. TPPA's measuring is sped up 8× and its solving 4×, as the
labels show; the screw pushes play in real time.

https://github.com/user-attachments/assets/b44dc264-d4de-49a6-92c8-99688389d28b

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
| AZ contact sensors | Two brass pads on the steel azimuth peg (screwed into the tripod or pier), insulated from it with Kapton, one per AZ push rod. A ground wire from the shield to a bracket bolt grounds the mount and rods, so a rod touching its pad pulls the input to GND |
| Power | **12 V** supply for the shield (this CNC Shield V4 takes 12 V only). The shield's power line to the Nano must be broken, so the Nano runs from USB only and the motor supply stays separate from it. The test: with 12 V on and USB unplugged, the Nano's 5V pin reads 0 V ([assembly step 4](hardware/README.md#4-the-board)) |

The printed parts, bought parts, fasteners, print settings and a step-by-step **assembly
guide** are in [hardware/](hardware/README.md): STEP files in the repo, STLs on the release
page and the Onshape model. They fit a JUWEI-17 **without drilling or modifying it**: the
altitude knob and the two azimuth push bolts come off and can go back on. Expect to adapt
the parts to another mount.

### Wiring

| Shield slot / pin | Function |
|---|---|
| X | AZ left screw motor |
| Y | AZ right screw motor |
| Z | ALT motor |
| D11 (end-stop header Z+ / Z−) | AZ left contact (INPUT_PULLUP, LOW = touching) |
| D10 (end-stop header Y+ / Y−) | AZ right contact (INPUT_PULLUP, LOW = touching) |
| GND (end-stop header) | Ground wire to a bracket bolt: grounds the mount and the push rods |
| D13 | Status LED: the Nano's own built-in LED, nothing to wire |

Left and right are as seen from the push-bolt side, facing north. The full wiring table is
in the [assembly guide](hardware/README.md#7-wiring).

This shield variant has STEP on D5/D6/D7 and DIR on D2/D3/D4. Check `config.h` against
your board: if no motor moves, try swapping those two sets of defines. That needs a build
from source: the prebuilt `.hex` has this board's pins.

**Set the DRV8825 current limit before connecting the motors.** Vref = I × 5 × Rs
(Rs = 0.1 Ω), so **0.65 V for a 1.3 A motor**. A wrong Vref is how the first set of drivers
here died.

- Check the small resistors on the driver read **R100** (0.1 Ω). If they don't, redo the sum
  with their value.
- Fit each driver the right way round: its **EN** pin goes to the shield's **EN** marking. A
  reversed DRV8825 dies the moment power goes on.
- Measure with 12 V on and the motors unplugged: meter between the driver's trimpot and
  GND. Turn the pot with an insulated screwdriver, a little at a time.
- **Never plug or unplug a motor with 12 V on.** It kills the driver.

## Firmware

**Prebuilt:** the software release
([v1.0.0](https://github.com/fess9999/AutoPolarAlign/releases/tag/v1.0.0)) has
`AutoPolarAlign-firmware-<version>.zip` with the firmware as a `.hex`, plus the PinTest
sketch (below). The `hardware-v…` releases only hold the STLs. Flash it with avrdude. It
comes with the Arduino IDE but isn't on the PATH: it's in
`%LocalAppData%\Arduino15\packages\arduino\tools\avrdude\<version>\bin\`. Or get it from
[its releases](https://github.com/avrdudes/avrdude/releases):

```
avrdude -c arduino -p atmega328p -P COM5 -b 115200 -D -U flash:w:AutoPolarAlign-1.4.hex:i
```

Run it in the folder where you unzipped the `.hex`, with your Nano's COM port. `-b 57600`
is for a Nano with the old bootloader: if 115200 gives `not in sync`, try 57600.

**From source:** `src/firmware/AutoPolarAlign/` is an Arduino sketch that needs the
[AccelStepper](https://www.airspayce.com/mikem/arduino/AccelStepper/) library: install it
from the Arduino IDE's Library Manager (*Tools → Manage Libraries*, search "AccelStepper").
Flash it from the Arduino IDE:

- Board **Arduino Nano**, Processor **ATmega328P** or **ATmega328P (Old Bootloader)**: many
  CH340 clones need the old one. `avrdude: not in sync: resp=0x41` means the wrong one, so
  try the other.

Either way, close the Serial Monitor and NINA first, so the port is free. Settings
(speeds, AZ direction map, ALT up-sign, backlash) live in EEPROM and survive re-flashing.

The firmware speaks a line-based ASCII protocol at 115200 baud. `IDENTIFY` answers
`APA:<version>`. The full command set, for testing axes by hand from a serial terminal,
is in [docs/protocol.md](docs/protocol.md).

A first flash prints `WARN:EEPROM_RESET` once: there were no settings yet, so it loaded the
defaults. That's expected. Then set up the directions, see [First setup](#first-setup).

`src/firmware/PinTest/` is an optional sketch that only prints the two contact pads' state
(D11 = L, D10 = R) twice a second. Flash it to check the pads before the real firmware.

## NINA plugin

**The full guide is in [docs/plugin.md](docs/plugin.md):** installing, connecting, every
setting, presets, running from the dock panel or a sequence, what it learns, and the log files.

In short:

- Needs [N.I.N.A.](https://nighttime-imaging.eu/) 3.x with the **Three Point Polar
  Alignment** plugin (tested with 2.2.6.2) and the **Advanced API** plugin (ninaAPI, tested
  with 2.2.15.1) with its WebSocket server enabled (default port 1888).
- Install: unzip `AutoPolarAlign-plugin-<version>.zip` from the software release
  ([v1.0.0](https://github.com/fess9999/AutoPolarAlign/releases/tag/v1.0.0)) into
  `%LocalAppData%\NINA\Plugins\3.0.0\`, or build it ([Building](#building)), which copies the
  DLL there for you. Restart NINA.
- **Options → Plugins → AutoPolarAlign:** choose the COM port, set the TPPA exposure, filter
  and slew target and the alignment levels, and save them as presets (e.g. *East*, *West*).
- Run from the **AutoPolarAlign** dock panel in Imaging, or with the **Auto Polar Align**
  instruction (Telescope category) in a sequence.

## First setup

Do this once, after flashing and installing the plugin, before the first run. Everything
is in the dock panel's **Advanced** section (click it to expand), which works while NINA owns
the COM port. The serial commands in brackets do the same from a terminal with NINA closed
(see [docs/protocol.md](docs/protocol.md)).

At full step a 200:1 motor makes 40,000 steps per output turn, so small moves are hard to
see. Set **Steps** to **5000–10000** (an eighth to a quarter of a turn) for the direction
checks below. Judge each move by eye: only the screw you jog turns, so watch it against the
other push bolt, which stays still.

1. **Read the controller.** Press **Read from Arduino** under *Firmware Settings*. **Apply to
   Arduino** stays disabled until a read has worked, so it can never send the panel's own
   defaults over yours.
2. **Contact pads.** With nothing touching, the dock's AZ diagram shows both TCH-L and TCH-R
   open (`GET TOUCH` → `L:0|R:0`). Touch the left pad with a wire to the Nano's GND: TCH-L
   lights green (a terminal shows `TOUCH L`). Same for the right pad.
3. **AZ motor direction.** Press **>** on the *X (AZ-L)* row and watch the left screw.
   - If it moved towards the peg, set **AZ X** to **+1**; if away, **−1**. Y follows
     automatically as the opposite sign, which is what the firmware needs. Press **Apply to
     Arduino**.
   - Press **>** on the *Y (AZ-R)* row too. With **AZ X = +1** the right screw must also
     move towards the peg on **>** (with −1, on **<**). If it goes the other way, **switch off
     the 12 V**, then swap the two wires of one coil on the right motor's plug: the firmware
     assumes both screws extend on the same jog sign.
   - Jog each screw back out a little afterwards (**<** with +1, **>** with −1).
4. **ALT direction.** Press **>** on the *Z (ALT)* row. If the altitude went up, set **ALT up
   sign** to **+1**; if down, **−1**. Press **Apply to Arduino**.
5. **Bring the screws onto the peg.** First by hand: jog each screw towards the peg in
   4000-step jogs and watch it. When the rod meets its pad, its TCH light must come on. If
   the rod visibly touches and TCH stays dark, **stop**: the ground path is broken, and
   **Home AZ** would drive the screw into the peg with nothing to stop it. Check the meter
   test in [assembly step 5](hardware/README.md#5-push-rods-and-az-motors). Jog
   both screws back a little, then press **Home AZ**. Each screw advances at most
   `MAX_APPROACH` steps (20,000, about 0.5 mm of rod) and stops at its pad. If the log shows
   `ERROR:HOME:AZ:NOTOUCHED`, the screw is further away: press **Home AZ** again until both
   touch. The push rods must close the circuit themselves: if a pad only reacts to the GND
   wire and never to its rod, the rods have no ground path back to the Nano: check the
   ground wire on the bracket bolt ([assembly step 3](hardware/README.md#3-brackets-links-and-the-ground-wire)).
6. **AZ and ALT against TPPA.** Start NINA's **Three Point Polar Alignment** on its own and
   let it reach the adjustment screen, where it tells you which way to move. Press **AZ L**:
   the azimuth must move the way TPPA calls *left* (its azimuth error shrinks when TPPA asks
   for left). If it moves right, **switch off the 12 V**, swap the X and Y motor plugs
   **and** the D10 and D11 pad wires, then repeat steps 3 and 5. From then on the screw on X
   and D11 is the one on your right: where these docs say *left*, read *the X screw*. Press
   **ALT UP** the same way: if the altitude goes down, flip **ALT up sign**.
7. **Leave the rest at the defaults.** `HOME_PRELOAD` 300 suits the brass pads (*Home
   preload* in the panel). The plugin learns the AZ steps per arcminute and the ALT backlash
   on its first runs; **Reset Learning** clears them if the mechanics change.

Then close TPPA, set a preset's TPPA exposure and starting point, and press **Start**.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `avrdude: not in sync` when flashing | Wrong bootloader option: switch Processor between ATmega328P and ATmega328P (Old Bootloader), or with avrdude `-b` between 115200 and 57600. Close NINA and any serial terminal first |
| The COM port won't open | Another program has it: NINA, the Arduino Serial Monitor or a terminal. Only one at a time |
| `WARN:EEPROM_RESET` after flashing | Normal on a new Nano or after a settings-layout change. Redo [First setup](#first-setup) steps 3–4 |
| **Apply to Arduino** is greyed out | Press **Read from Arduino** first |
| `ERROR:ARGS` on `SET AZ_MAP` | The two signs must be opposite (`-1 +1` or `+1 -1`), see `AZ_MAP` in [docs/protocol.md](docs/protocol.md) |
| A motor hums or doesn't turn | Vref too low or too high, a coil pair swapped, or no 12 V on the shield |
| `ERROR:AZ:NOTOUCHED` / `ERROR:HOME:AZ:NOTOUCHED` | The screw didn't reach its pad within `MAX_APPROACH`. Press **Home AZ** again. If it keeps happening with the screw on the pad, the touch isn't seen: check the pad wire, and the ground wire from the shield to the bracket bolt |
| A pad reads touching with nothing on it | The pad is shorted to the steel peg (Kapton cut through) or its wire is pinched to ground |
| Touches flicker | Tarnished brass: clean the pads or wipe on a little contact grease |
| `ERROR:AZ:RETRACT_STUCK` | The retract screw backed off but its pad never opened: usually a pad shorted to the peg, as above |
| The mount moves the wrong way during a run | Redo [First setup](#first-setup) steps 3, 4 and 6 |
| TPPA timeouts, or a run that ends without converging | Check that TPPA works on its own (plate solving, the mount can slew to the start point). Clouds make TPPA stall; the plugin stops after its timeout |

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
- `src/nina-plugin/AutoPolarAlign.slnx` opens both projects in Visual Studio 2022 17.13 or
  later; `dotnet build` on the `.slnx` needs the .NET SDK 9.0.200 or later. The commands
  above build the project files directly and work with the .NET 8 SDK.

## Repository layout

| Path | What |
|---|---|
| `src/firmware/AutoPolarAlign/` | Arduino firmware |
| `src/firmware/PinTest/` | Contact-pad check sketch (D11/D10), optional |
| `src/nina-plugin/AutoPolarAlign.NinaPlugin/` | NINA plugin (.NET 8, WPF) |
| `src/nina-plugin/AutoPolarAlign.Tests/` | xUnit tests |
| `external/AstroCore/` | Shared code (submodule) |
| `hardware/` | Printed parts (STEP), renders, bill of materials |
| `docs/` | The plugin guide (`plugin.md`), the serial protocol (`protocol.md`) and screenshots |

## Licence

- NINA plugin and docs: **MIT**, see [LICENSE](LICENSE).
- Firmware (`src/firmware/`): **GPL-3.0-or-later**, see [src/firmware/LICENSE](src/firmware/LICENSE),
  because it links AccelStepper (GPL-3.0).
- Hardware design files (`hardware/`, the STLs and the Onshape model): **CERN-OHL-S-2.0**, see
  [hardware/LICENSE](hardware/LICENSE).
