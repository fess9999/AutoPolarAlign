# Hardware

Printed parts that put three worm-gear steppers on the polar-alignment screws of a
**JUWEI-17** mount. They are made for that mount's head. On another mount, start from
the Onshape model and adapt it.

Fitted to the mount, with the motors in place:

![The printed housing and motors on a JUWEI-17, front](images/photo-mount-head-front.jpg)
![The same from the side, under the scope](images/photo-mount-head-side.jpg)

Inside, with the CNC Cover off: the Nano and CNC Shield on the CNC Plate, wired to the
three motors and the two contact pads.

![The Nano and CNC Shield mounted inside the housing](images/photo-cnc-board.jpg)

The model:

![Assembly, front](images/assembly-iso.png)
![Assembly, back](images/assembly-back.png)
![Assembly, top](images/assembly-top.png)

## Files

| Where | What |
|---|---|
| [Onshape, version v1.2](https://cad.onshape.com/documents/6aabb251c06fb8d4a211ed7f/v/9d1e22f4c54143e09b458897/e/8c6e0f940a75dbc122ab8a1d) | The source model (Part Studio **PA**). Copy the document to edit it |
| `step/` | One STEP AP242 file per printed part. Each file declares its own unit (metres or mm), which CAD and slicers read |
| [Releases](https://github.com/fess9999/AutoPolarAlign/releases) | `AutoPolarAlign-hardware-v1.2-stl.zip`: one STL per printed part, in mm |

The STLs are only on the release page because they are large (75 MB). File names
end in the quantity to print, e.g. `az-coupler_x2`.

## Printed parts

PETG, 15 % infill. Load-bearing parts get 8 walls (perimeters), the rest 4.

| Part | Qty | Walls | Infill | Notes |
|---|---|---|---|---|
| Left Bracket | 1 | 8 | 15 % | |
| Right Bracket | 1 | 8 | 15 % | |
| Left Az Motor Plate | 1 | 8 | 15 % | |
| Right Az Motor Plate | 1 | 8 | 15 % | |
| Alt Motor Plate | 1 | 8 | 15 % | |
| Alt Motor Support | 1 | 8 | 15 % | |
| Alt Coupler | 1 | 8 | 15 % | |
| Az Coupler | 2 | 8 | 15 % | |
| Alt Bolt | 2 | 8 | 15 % | |
| Upper Link | 1 | 8 | 15 % | |
| Bottom Link | 1 | 8 | 15 % | |
| Left Wall | 1 | 4 | 15 % | |
| Right Wall | 1 | 4 | 15 % | |
| CNC Plate | 1 | 4 | 15 % | Holds the Nano + CNC Shield |
| CNC Cover | 1 | 4 | 15 % | |
| Peg Washer | 1 | 8 | **100 %** | Sits at the foot of the azimuth peg, under the contact pads. See [AZ contact sensors](#az-contact-sensors) |

Use PETG, not PLA. PLA creeps under steady screw load and softens in the sun.

The model also contains parts you do **not** print. They are there for fit only: the
JUWEI-17 head, its central Pin, Alt Axis, Alt Shaft, the motor shafts and the Azimuth Peg.
The peg is the mount's own steel one, fitted with contact pads (see
[AZ contact sensors](#az-contact-sensors)).

## Bought parts

The links are examples of what was bought for this build in 2026. Listings change, so
check the description, not just the link.

| Part | Qty | Notes |
|---|---|---|
| CNC Shield V4 + Arduino Nano 3.0 + 3× DRV8825 | 1 kit | Sold as one kit, about €10 in 2026 ([example source](https://www.aliexpress.com/item/1005009968102457.html): pick the **"DRV8825 Kit"** option, not A4988). CH340 Nano clones are fine. Set the DRV8825 Vref before connecting the motors (main README) |
| 5840-42BY worm-gear stepper, **200:1, single shaft** | 3 | NEMA 17, max 7 N·m, rated 12–24 V but run at 12 V here. Two for AZ, one for ALT. About €33 each in 2026 ([example source](https://www.aliexpress.com/item/1005009935366305.html): pick **"Single shaft"** and **"Gearbox ratio 200"**. The listing photo shows 1:50, and the plugin's defaults assume 200:1) |
| 12 V power supply | 1 | For the shield, which takes 12 V only. Unsolder the shield's power line to the Nano: the Nano runs from USB only, keeping it isolated from the motor supply |
| AZ push rods | 2 | M6 stainless threaded rod, cut to about 50 mm |
| Brass strip | 1 | 25 mm wide, 0.25–0.3 mm thick. Makes the two contact pads |
| Kapton (polyimide) tape | 1 roll | About 30 mm wide, silicone adhesive. Insulates the pads from the steel peg |
| Epoxy and heat-shrink tube | | To hold the pads on the peg |
| Screws | | Assortment of M3, M4 and M6 |
| Hook-up wire | | Two wires from the contact pads to the shield |

## AZ contact sensors

![The azimuth peg with its two brass contact pads](images/photo-azimuth-peg.jpg)

The two AZ push rods press against the mount's own azimuth peg from either side: the 8 mm
steel peg that screws into the head with M6. A brass pad on each side of the peg is the
contact. To make them:

1. Slide the printed Peg Washer over the foot of the peg, onto the head. The pads stand on it.
2. Wrap the peg in Kapton tape, straight round.
3. Cut two pads from the brass strip, about 20 mm long, and curve each into a half shell
   that fits the peg. File the edges smooth. Solder a wire to each pad before fitting it.
4. Fit the pads on the left and right sides, where the push rods meet the peg, with a gap
   front and back so the pads never touch each other. Leave the Kapton at least 2.5 mm
   proud of every brass edge, so a push rod can never touch bare steel.
5. Fix the pads with epoxy and heat-shrink bands.
6. Round or chamfer the sawn tips of the M6 push rods, so they don't dig into the brass.

- Left pad → **D11**, right pad → **D10**. Both inputs use the internal pull-up.
- The push rods are grounded through the mount. When a push rod touches its pad, the
  input goes LOW and the firmware reports `TOUCH L` or `TOUCH R`.
- Brass tarnishes outdoors. If the touches start to flicker, clean the pads or wipe on a
  little contact grease.

Check each sensor before the first run: short its pad to GND with a wire and watch for
the `TOUCH` line in a serial terminal. Fit the push rods close to their pads: the worm gears
self-lock, so once the motors are on the rods only move under power. `HOME AZ` then brings
them onto the pads, at most `MAX_APPROACH` steps per try (20,000 by default, about 0.5 mm of
rod), so repeat it if a screw starts further away. See *First setup* in the
[main README](../README.md#first-setup).

## Licence

The hardware design files (`hardware/`, the STEP and STL files and the Onshape model)
are licensed under the **CERN Open Hardware Licence v2, Strongly Reciprocal**
(CERN-OHL-S-2.0). See [LICENSE](LICENSE). The code in this repository has its own
licences, see the main README.
