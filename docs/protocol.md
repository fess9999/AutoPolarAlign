# Serial protocol (firmware 1.2)

ASCII lines at **115200 8N1**, terminated with CRLF. The Nano resets whenever the port opens
and prints `APA:READY` once booted. Motion commands answer `ACK` at once and `DONE:…` when
the move finishes. Other commands answer `OK` or a value. Errors are `ERROR:<reason>`
(`ARGS`, `BUSY`, `UNKNOWN`, …).

Every `SET` is saved to EEPROM immediately and survives power-off and re-flashing.

## Status

| Command | Reply |
|---|---|
| `IDENTIFY` | `APA:1.2` |
| `STATUS` | `IDLE\|X:<x>\|Y:<y>\|Z:<z>\|AZ:<az>\|ALT:<alt>` (`MOVING` while busy) |
| `GET POS` / `GET POS X\|Y\|Z\|AZ\|ALT` | all positions, or one |
| `GET CONFIG` | `MICROSTEP_CFG:…\|SPEED_X:…\|…\|AZ_MAP:…\|BACKLASH_Z:…\|MAX_APPROACH:…\|ALT_UP_SIGN:…` |
| `GET BACKLASH` | `X:<n>\|Y:<n>\|Z:<n>\|ZDIR:+1\|-1\|0\|ALTDIR:UP\|DOWN\|NONE` |
| `GET TOUCH` | `L:0\|1\|R:0\|1` (1 = screw touching the rod) |

`AZ` is the logical azimuth position (push steps only, approach excluded). `ALT` is signed so
that UP is positive.

## Motion

| Command | Reply | Notes |
|---|---|---|
| `MOVE AZ L <steps>` | `ACK` → `DONE:AZ:L:<az>` | Right screw (Y) pushes, left (X) retracts. First the push screw advances to the rod and the retract screw backs off until its contact opens. Then both run `<steps>` together. |
| `MOVE AZ R <steps>` | `ACK` → `DONE:AZ:R:<az>` | Mirror image: left screw (X) pushes. |
| `MOVE ALT UP\|DOWN <steps>` | `ACK` → `DONE:ALT:UP\|DOWN:<alt>` | Applies `BACKLASH Z` on a direction reversal. |
| `MOVE AZ L\|R <n> ALT UP\|DOWN <m>` | `ACK` → both `DONE` lines, in either order | Both axes at once. |
| `HOME AZ` | `ACK` → `DONE:HOME:AZ:X:<x>:Y:<y>` | Both AZ screws to rod contact. The plugin does this at the end of every run. |
| `JOG X\|Y\|Z <±steps>` | `ACK` → `DONE:<axis>` | Raw move. No approach and no backlash. For setup and testing. |
| `SEEK X\|Y <maxSteps>` | `ACK` → `DONE:SEEK:<axis>:<pos>` | Drive one AZ screw until it touches the rod. |
| `TEST X\|Y\|Z <steps>` | | One step per second, blocking. For checking wiring. |
| `STOP` | `OK` | Halt all motors. |
| `RELEASE` | `OK` | Disable the drivers. The worm gears hold position. |
| `RESET` | `OK` | Zero the position counters. |

AZ errors: `ERROR:AZ:NOTOUCHED` (the push screw never reached the rod within `MAX_APPROACH`)
and `ERROR:AZ:RETRACT_STUCK` (the retract screw never cleared). A NOTOUCHED aborts the ALT half
of a combined move as well.

## Unsolicited lines

| Line | Meaning |
|---|---|
| `TOUCH L\|R X:<x> Y:<y>` | That screw made contact with the rod (debounced 10 ms) |
| `RELEASE L\|R X:<x> Y:<y>` | That screw lost contact |
| `DBG:AZ:START:pushTouch=…,retractTouch=…,X=…,Y=…` | State when a `MOVE AZ` arrived |
| `DBG:AZ:CLEAR:steps=<n>` | Steps the retract screw backed off before its contact opened |
| `DBG:AZ:CONTACT:steps=<n>` | Steps the push screw travelled to reach the rod |
| `DBG:AZ:END:X=…,Y=…` | Positions just before `DONE:AZ` |

## Configuration

| Command | Default | Notes |
|---|---|---|
| `SET SPEED X\|Y\|Z <steps/s>` | 1500 | |
| `SET ACCEL X\|Y\|Z <steps/s²>` | 2000 | |
| `SET MICROSTEP_CFG <n>` | 1 | Full step on DRV8825 |
| `SET AZ_MAP <±1> <±1>` | `-1 +1` | Direction sign of X and Y for "towards the rod" |
| `SET ALT_UP_SIGN +1\|-1` | -1 | Which Z direction raises the altitude |
| `SET BACKLASH X\|Y\|Z <steps>` | 0 | The plugin learns and sets Z itself |
| `SET LASTDIR X\|Y\|Z +1\|-1\|0` | | Override the remembered last direction (0 = unknown) |
| `SET MAX_APPROACH <steps>` | 20000 | Travel limit for an approach before NOTOUCHED |
| `SET LED ON\|OFF` | ON | |
