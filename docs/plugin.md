# The NINA plugin

How to install the AutoPolarAlign plugin, set it up and run it, from the dock panel or from a
sequence. This page assumes the hardware is built and has been through
[First setup](../README.md#first-setup): the directions are set and both AZ screws home onto
their pads.

![The dock panel during a run, with TPPA beside it](images/plugin-mid-run.png)

## Before you start

The plugin doesn't take the pictures or solve them. It drives NINA's
**Three Point Polar Alignment** (TPPA) plugin through the **Advanced API** plugin, reads the
error after each solve, and turns the screws. So TPPA has to work on its own first:

- [N.I.N.A.](https://nighttime-imaging.eu/) 3.x, with the camera and mount connected and a
  working plate solver.
- **Three Point Polar Alignment** from the NINA plugin store (tested with 2.2.6.2). Run it once
  by hand and check it reaches its adjustment screen.
- **Advanced API** (ninaAPI) from the plugin store (tested with 2.2.15.1), with its
  **WebSocket server enabled**. The default port is 1888.
- The AutoPolarAlign controller on USB, with the firmware flashed.

## Install

1. Download `AutoPolarAlign-plugin-<version>.zip` from the software release
   ([v1.0.0](https://github.com/fess9999/AutoPolarAlign/releases/tag/v1.0.0)). The
   `hardware-v…` releases only hold the STLs.
2. Close NINA and unzip it into `%LocalAppData%\NINA\Plugins\3.0.0\`. That gives you
   `…\Plugins\3.0.0\AutoPolarAlign\AutoPolarAlign.NinaPlugin.dll`.
3. Start NINA. **Options → Plugins** should list AutoPolarAlign.

To update, close NINA and replace the DLL. Settings, presets and the learned calibration live
elsewhere (see [Files and logs](#files-and-logs)) and are kept.

## Connect the controller

**Options → Plugins → AutoPolarAlign**, section *Controller*:

![The plugin's Options page: Controller, Presets, TPPA imaging and Alignment loop](images/plugin-options.png)

*The Options page. The levels and aggressiveness in this picture are a test setup, not the
defaults: the defaults are in the tables under [Settings](#settings).*

- Pick the **COM port** and press **Connect**. The dot turns green and the status reads
  *Connected — COM5 (firmware 1.4)*, with your port.
- **Connect automatically** (the switch under the buttons, on by default; v1.0.0 shows it without a label) connects at NINA start and reconnects by itself
  after the USB cable is unplugged and plugged back in. **Disconnect** pauses that until you
  press Connect or restart NINA.
- **Scan** tries every free COM port and keeps the first that answers as the controller. Every
  Arduino it opens reboots, other devices' boards included, so pick the port by hand if you
  can.

Only one program can hold the port. Close the Arduino Serial Monitor or any terminal first.
The dock panel shows the same connection state at its top.

## Settings

Everything below is on the same Options page ([picture above](#connect-the-controller)).
Hover over any row for a short explanation.

### TPPA imaging

These are passed to TPPA for each run.

| Setting | Default | What it does |
|---|---|---|
| WebSocket URL | `ws://localhost:1888/v2/tppa` | The Advanced API's TPPA socket. Change it only if the Advanced API runs on another port or PC |
| Exposure | 3 s | Exposure of each plate-solve frame. Raise it in moonlight or haze: too few stars gives a wall of "Plate solve failed" retries |
| Gain | 100 | Camera gain for those frames |
| Binning | 1 | Higher binning solves faster and reaches fainter stars, at lower positional precision |
| Filter | Current | The filter for TPPA frames. *Current* keeps whatever is in the wheel. A broadband filter (L) solves best |
| Slew azimuth | 300° | Where TPPA points for its three measurements. East and West presets mostly differ here |
| Slew altitude | 45° | The altitude for those measurements |

Pick a slew target that's clear of trees and buildings from your site, and away from the
meridian and the pole. The defaults are a clear patch of the author's sky.

### Alignment loop

| Setting | Default | What it does |
|---|---|---|
| Levels | `40 90 15m` | The error bands the loop works in. The lowest level is the target. See below |
| Max iterations | 10 | The most fresh 3-point measurements in one run. Each costs about a minute. Reaching it ends the run as *MaxIterations*, not converged |
| Probe steps | 5000 | Steps used to measure an axis before the plugin has learned it. Only used with an empty calibration |
| Aggressiveness | 50 % | How much of the remaining error each correction aims to remove. Below 100 % it stops a correction overshooting through zero |
| Max corrections/iter | 5 | The most corrections inside one TPPA session before the loop re-measures. Reaching it isn't a failure; it just costs one more measurement |
| Max steps | 100,000 | The largest single move on either axis. A backstop against a wrong coefficient asking for a huge move |

**Levels.** Each axis (AZ and ALT, separately) starts every iteration in a band between two
levels. Its job in that iteration is to drop below the next level down. Once it does, it stops
moving and the loop takes a fresh 3-point measurement. An axis is **converged** when it is
below the lowest level, and the run ends when both are.

- Type 2 to 6 values separated by spaces, in any order: `40 90 15m` or `40" 1.5' 15'`.
- `40` or `40"` is arcseconds, `1.5m` or `1.5'` arcminutes, `2d` or `2°` degrees. A bare whole
  number is arcseconds, a bare decimal is arcminutes.
- The line under the field estimates how many corrections each band takes at the current
  aggressiveness.
- The default, `40 90 15m`, means bands at 40″, 90″ and 15′. The field shows each level in
  the largest unit that keeps it whole.
- More levels give more re-measurements on the way down: slower, but each correction starts
  from a fresher reading. The lowest level is the one you're most likely to change. With 40″,
  the author's runs usually finish at 10–25″.

### Presets

A preset is a named copy of all the TPPA imaging and alignment-loop settings above. The COM
port, the connection settings and the learned calibration aren't part of it.

- Type a name and press **Save**. Pick one from the list and press **Load** to apply it.
  Selecting it alone does nothing. **Delete** removes the file.
- **(Default)** isn't a file: it's the live settings, as they are now.
- The usual pair is *East* and *West*, with the slew azimuth on each side of the meridian.
  Keep everything else the same until you have a reason to change it.

The dock panel has the same preset list and **Load** button.

## Run it from the dock panel

Open the **AutoPolarAlign** panel in NINA's Imaging tab.

**Before pressing Start:**

- Rough-align the mount by eye, or with the panel's jog buttons. The azimuth should be within
  **2–3°** of the pole. The altitude can start anywhere within its screw's range.
- Leave the mount's azimuth lock slightly tight. The altitude lock stays hand tight.
- Close TPPA if you opened it by hand. The plugin starts it, and needs the camera free.
- Make sure the mount can slew to the preset's slew target, and that the camera is roughly in
  focus.

Load a preset and press **Start**. The plugin starts TPPA, which slews to the slew target and
takes its three measurements. From then on TPPA keeps solving one frame after another, and the
plugin moves the screws between frames.

![Correcting: the motors push while TPPA keeps solving](images/plugin-correcting.png)

**What the panel shows:**

| Part | What it shows |
|---|---|
| Status | What the loop is doing now, and the iteration number |
| Polar Error | The AZ, ALT and total error from the latest solve |
| Iteration Start | The reading at the start of this iteration, before any correction. It stays fixed while *Polar Error* updates |
| Derived Coefficients | What the plugin has learned: AZ steps (a take-up plus steps per arcminute) and ALT steps per arcminute. See [Learning](#learning) |
| Error Trend | Every reading over time, with the levels as dashed lines and a mark at each iteration start. Zoom with the mouse wheel or **− / + / Auto** |
| AZ top view, ALT side view | The screws, the peg and the motors as they move. **TCH-L** and **TCH-R** light up when a screw touches its pad |
| Advanced | Jog buttons, single moves and the controller's settings, used in [First setup](../README.md#first-setup) |

**How a run ends:**

| End | What happens |
|---|---|
| **Converged** | Both axes are below the lowest level. The plugin brings both AZ screws onto the peg (Home AZ) so the mount is held from both sides, then releases the motors |
| **MaxIterations** | Max iterations used up. The screws are homed the same way. Press Start again to carry on from where it is |
| **Stop** | Your **Stop**. The motors stop at once and are released; the screws are not homed |
| **Error** | The status says why: a motor error, a lost controller, or TPPA timing out after 120 s without a solve (usually clouds) |

TPPA is stopped at the end of every run, so the camera is free again.

![Converged at 20″](images/plugin-converged.png)

## Run it from a sequence

The instruction is **Auto Polar Align**, in the sequencer's **Telescope** category.

- Choose a **Preset** on the instruction, or leave it at *(Default)* for the current settings.
  The chosen preset is loaded into the plugin's settings when the instruction runs, as if
  you'd pressed Load.
- The instruction shows a warning sign with the reason if the controller isn't connected, the
  camera or mount isn't connected, or TPPA or the Advanced API isn't installed, and NINA warns
  about it when you start the sequence. The sign updates when the controller connects or
  drops. If the controller still isn't connected when the instruction runs, it fails.
- **Converged** and **MaxIterations** both let the sequence carry on. An **Error** fails the
  instruction, and NINA's own error handling for the sequence applies.
- Stopping the sequence or skipping the instruction stops the motors at once, as **Stop** does.
- TPPA is always stopped at the end, so the camera is free for the next instruction.
- A sequence run doesn't write a session log. Its lines go to NINA's own log, starting with
  `AutoPolarAlign:`.

**Where to put it:** after the equipment is connected and the mount unparked (and, if you
like, the camera cooled), and before you slew to the target, centre it, focus and start
guiding. Polar alignment moves the mount's axes, so anything that depends on pointing comes
after it.

## Learning

The plugin learns how its own mechanics respond and stores that in `calibration.json`,
separately from the settings and presets:

- **AZ:** a take-up (the steps a push spends before the mount moves at all) and steps per
  arcminute after that.
- **ALT:** steps per arcminute, and the backlash when the altitude reverses.
- The direction of the last AZ push, so the first push of the next run is judged correctly.

On the very first run the plugin knows nothing yet, so it moves each axis by **Probe steps**
and measures the result. It then keeps refining with every correction, so the first few runs
are slower than later ones.

Press **Reset Learning** (greyed out during a run) when the mechanics change: new push rods, a
different peg or pads, other motors or gear ratio. The next run starts from probe steps again.

## Files and logs

Everything lives in `%LocalAppData%\NINA\AutoPolarAlign\`:

| File | What it holds |
|---|---|
| `settings.json` | The current settings, the (Default) preset |
| `calibration.json` | What the plugin has learned (see [Learning](#learning)) |
| `Presets\<name>.json` | One file per saved preset |
| `logs\session_<date>_<time>.log` | One per **Start**: the preset and its parameters, the learned values carried in, every reading and every move |
| `logs\run_<date>_<time>.log` | One per NINA start: everything the panel logged while NINA was open, including the controller's serial lines |

To ask for help or report a bug, [open an issue](https://github.com/fess9999/AutoPolarAlign/issues/new/choose)
on GitHub. Attach the session log of the run in question, and NINA's own log from the same
time.

## Troubleshooting

See [Troubleshooting](../README.md#troubleshooting) in the main README. The usual causes of
trouble are TPPA not working on its own (plate solving, or a slew target it can't reach),
clouds, and a direction setting that has to be redone after the wiring changed.
