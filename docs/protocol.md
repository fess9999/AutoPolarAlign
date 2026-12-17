# Serial protocol (firmware 1.4)

ASCII lines at **115200 8N1**, terminated with CRLF (a bare LF works too). The Nano resets
whenever the port opens and prints `APA:READY` once booted. Motion commands answer `ACK` at
once and `DONE:…` when the move finishes. Other commands answer `OK` or a value.

Only one program can hold the COM port. Close NINA (or disconnect the plugin) before using a
serial terminal, and close the terminal before starting NINA. With NINA running, use the
dock panel's **Advanced** section instead: it sends the same commands.

`SET` commands are saved to EEPROM at once and survive power-off and re-flashing. The
exception is `SET LASTDIR`: only Z's last direction is kept.

## Status

| Command | Reply |
|---|---|
| `IDENTIFY` | `APA:1.4` |
| `STATUS` | `IDLE\|X:<x>\|Y:<y>\|Z:<z>\|AZ:<az>\|ALT:<alt>` (`MOVING` while busy) |
| `GET POS` / `GET POS X\|Y\|Z\|AZ\|ALT` | all positions, or one |
| `GET CONFIG` | `MICROSTEP_CFG:…\|SPEED_X:…\|…\|AZ_MAP:…\|BACKLASH_Z:…\|MAX_APPROACH:…\|ALT_UP_SIGN:…\|LED:ON\|OFF\|HOME_PRELOAD:…` (`HOME_PRELOAD` since 1.3) |
| `GET BACKLASH` | `X:<n>\|Y:<n>\|Z:<n>\|ZDIR:+1\|-1\|0\|ALTDIR:UP\|DOWN\|NONE` |
| `GET TOUCH` | `L:0\|1\|R:0\|1` (1 = screw touching the peg) |

`X`, `Y` and `Z` are raw motor positions in steps. `AZ` is the logical azimuth position (push
steps only, approach excluded). `ALT` is signed so that UP is positive. `RESET` zeroes them.

## Motion

| Command | Reply | Notes |
|---|---|---|
| `MOVE AZ L <steps>` | `ACK` → `DONE:AZ:L:<az>` | Right screw (Y) pushes, left (X) retracts. First the push screw advances to the peg and the retract screw backs off until its contact opens. Then both run `<steps>` together. |
| `MOVE AZ R <steps>` | `ACK` → `DONE:AZ:R:<az>` | Mirror image: left screw (X) pushes. |
| `MOVE ALT UP\|DOWN <steps>` | `ACK` → `DONE:ALT:UP\|DOWN:<z>` | Applies `BACKLASH Z` on a direction reversal. `<z>` is the raw Z position, not the signed `ALT`. |
| `MOVE AZ L\|R <n> ALT UP\|DOWN <m>` | `ACK` → both `DONE` lines, in either order | Both axes at once. |
| `HOME AZ` | `ACK` → `DONE:HOME:AZ:X:<x>:Y:<y>` | Both AZ screws to peg contact. The plugin does this at the end of every run. Since 1.3 each screw stops at contact; once both touch, both are driven `HOME_PRELOAD` steps further together (`DBG:HOME:AZ:PRELOAD:steps=<n>,X=<x>,Y=<y>`), which loads the thread flanks toward the peg. No preload when both touched at start, so a repeated HOME doesn't stack. Gives up after `MAX_APPROACH` steps per screw. |
| `SEEK X\|Y <maxSteps>` | `ACK` → `DONE:SEEK:<axis>:<pos>` | Drive one AZ screw towards the peg until it touches, at most `<maxSteps>`. Use it to bring a screw in from far away. |
| `JOG X\|Y\|Z <±steps>` | `ACK` → `DONE:<axis>` | Raw move of one motor. No approach and no touch checks. A `BACKLASH` value set for that axis is still added on a direction reversal (normally only Z has one, once the plugin has learned it). For setup and testing. |
| `MOVE AZ <±n> [ALT <±m>]` | `ACK` → `DONE:AZ` or `DONE:AZ,ALT` | Raw differential move: X by `n × AZ_MAP x`, Y by `n × AZ_MAP y`. **No touch checks**: it can drive a screw off the peg or into it. Testing only. |
| `MOVE ALT <±n>` | `ACK` → `DONE:ALT` | Raw Z move (no ALT up-sign). |
| `TEST X\|Y\|Z <±steps>` | `OK` when finished | One step per second, bypassing the motion code. **Blocking**: `TEST X 200` takes 200 s, and nothing (not even `STOP`) is read until it ends. For checking a driver's wiring with a few steps. |
| `STOP` | `OK` | Halt all motors. |
| `RELEASE` | `OK` | Disable the drivers. The worm gears hold position. |
| `RESET` | `OK` | Zero the position counters. |

At full step the 200:1 worm-gear motors make **40,000 steps per output-shaft turn**, so a
move under a few thousand steps is hard to see. Use about 4000 steps (a tenth of a turn) to
check a direction by eye.

## Errors

| Line | Meaning |
|---|---|
| `ERROR:ARGS` | Missing or invalid arguments, e.g. `SET AZ_MAP +1 +1` |
| `ERROR:BUSY` | A move is still running. Wait for its `DONE`, or send `STOP` |
| `ERROR:UNKNOWN` | Not a command |
| `ERROR:OVERFLOW` | The line was longer than 95 characters |
| `ERROR:AZ:NOTOUCHED` | The push screw never reached the peg within `MAX_APPROACH`. A NOTOUCHED aborts the ALT half of a combined move as well |
| `ERROR:AZ:RETRACT_STUCK` | The retract screw never cleared its contact |
| `ERROR:HOME:AZ:NOTOUCHED` | A screw didn't reach the peg within `MAX_APPROACH` during `HOME AZ`. Bring it closer with `SEEK`, then home again |
| `ERROR:SEEK:NOTOUCHED` | `SEEK` used all its steps without a touch |

## Unsolicited lines

| Line | Meaning |
|---|---|
| `APA:READY` | Booted (after every port open, since the Nano resets) |
| `WARN:EEPROM_RESET` | The EEPROM held no settings from this firmware (first flash, or a firmware whose settings layout changed), so every setting went back to its default. Expected once on a new Nano; set `AZ_MAP` and `ALT_UP_SIGN` again afterwards |
| `TOUCH L\|R X:<x> Y:<y>` | That screw made contact with the peg (debounced 10 ms) |
| `RELEASE L\|R X:<x> Y:<y>` | That screw lost contact |
| `DBG:AZ:START:pushTouch=…,retractTouch=…,X=…,Y=…` | State when a `MOVE AZ` arrived |
| `DBG:AZ:CLEAR:steps=<n>` | Steps the retract screw backed off before its contact opened |
| `DBG:AZ:CONTACT:steps=<n>` | Steps the push screw travelled to reach the peg |
| `DBG:AZ:PUSH:startPos=<n>` | The push phase started at this push-screw position |
| `DBG:AZ:END:X=…,Y=…` | Positions just before `DONE:AZ` |
| `DBG:HOME:AZ:START:touchL=…,touchR=…,X=…,Y=…` | State when a `HOME AZ` arrived |
| `DBG:HOME:AZ:PRELOAD:steps=<n>,X=…,Y=…` | Both screws touched; the preload starts |

## Configuration

| Command | Default | Notes |
|---|---|---|
| `SET SPEED X\|Y\|Z <steps/s>` | 1500 | |
| `SET ACCEL X\|Y\|Z <steps/s²>` | 2000 | |
| `SET MICROSTEP_CFG <n>` | 1 | Stored and reported only; the firmware doesn't use it. Microstepping is set by the jumpers under each driver: **remove all three** for full step, which every default here assumes |
| `SET AZ_MAP <x> <y>` | `-1 +1` | `x` = the `JOG` sign that moves the **left (X) screw towards the peg**. `y` must be `-x`: `MOVE AZ` drives the two screws in opposite directions, and Y's sign there is its retract direction. `SEEK` and `HOME AZ` extend both screws with `x`. A same-sign pair is refused with `ERROR:ARGS` (since 1.4), because it would drive both screws into the peg at once |
| `SET ALT_UP_SIGN +1\|-1` | -1 | The `JOG Z` sign that raises the altitude |
| `SET BACKLASH X\|Y\|Z <steps>` | 0 | The plugin learns and sets Z itself. Leave X and Y at 0 |
| `SET LASTDIR X\|Y\|Z +1\|-1\|0` | | Override the remembered last direction (0 = unknown) |
| `SET MAX_APPROACH <steps>` | 20000 | Travel limit for an approach (`MOVE AZ`, `HOME AZ`) before NOTOUCHED. 20000 steps is about 0.5 mm of M6 rod |
| `SET HOME_PRELOAD <steps>` | 300 | Since 1.3: steps both screws go into the peg together after HOME AZ contact; 0–5000, 0 = off. Stored in EEPROM outside the config block, so setting it resets nothing else |
| `SET LED ON\|OFF` | ON | |
