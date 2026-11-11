# Hardware

Printed parts that put three worm-gear steppers on the polar-alignment screws of a
**JUWEI-17** mount. They are made for that mount's head. On another mount, start from
the Onshape model and adapt it.

Fitted to the mount, with the motors in place:

![The printed housing and motors on a JUWEI-17, front](images/photo-mount-head-front.jpg)
![The same from the side, under the scope](images/photo-mount-head-side.jpg)

The model:

![Assembly, front](images/assembly-iso.png)
![Assembly, back](images/assembly-back.png)
![Assembly, top](images/assembly-top.png)

## Files

| Where | What |
|---|---|
| [Onshape, version v1.1](https://cad.onshape.com/documents/6aabb251c06fb8d4a211ed7f/v/281da67d6973f42ff695a24e/e/8c6e0f940a75dbc122ab8a1d) | The source model (Part Studio **PA**). Copy the document to edit it |
| `step/` | One STEP AP242 file per printed part, in mm |
| [Releases](https://github.com/fess9999/AutoPolarAlign/releases) | `AutoPolarAlign-hardware-v1.1-stl.zip`: one STL per printed part, in mm |

The STLs are only on the release page because they are large (77 MB). File names
end in the quantity to print, e.g. `az-coupler_x2`.

## Printed parts

PETG, 15 % infill. Load-bearing parts get 8 walls (perimeters), the rest 4.

| Part | Qty | Walls | Infill | Notes |
|---|---|---|---|---|
| Azimuth Peg | 1 | 8 | **100 %** | What the two AZ push rods press against. Carries the contact plates, see below |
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

Use PETG, not PLA. PLA creeps under steady screw load and softens in the sun.

The model also contains parts you do **not** print. They are there for fit only: the
JUWEI-17 head, its central Pin, Alt Axis, Alt Shaft and the motor shafts.

## Bought parts

The links are examples of what was bought for this build in 2026. Listings change, so
check the description, not just the link.

| Part | Qty | Notes |
|---|---|---|
| CNC Shield V4 + Arduino Nano 3.0 + 3× DRV8825 | 1 kit | Sold as one kit, about €10 in 2026 ([example source](https://www.aliexpress.com/item/1005009968102457.html): pick the **"DRV8825 Kit"** option, not A4988). CH340 Nano clones are fine. Set the DRV8825 Vref before connecting the motors (main README) |
| 5840-42BY worm-gear stepper, **200:1, single shaft** | 3 | NEMA 17, max 7 N·m, rated 12–24 V but run at 12 V here. Two for AZ, one for ALT. About €33 each in 2026 ([example source](https://www.aliexpress.com/item/1005009935366305.html): pick **"Single shaft"** and **"Gearbox ratio 200"**. The listing photo shows 1:50, and the plugin's defaults assume 200:1) |
| 12 V power supply | 1 | For the shield, which takes 12 V only. Unsolder the shield's power line to the Nano: the Nano runs from USB only, keeping it isolated from the motor supply |
| AZ push rods | 2 | M6 stainless threaded rod, cut to about 50 mm |
| Steel contact plates | 2 | About 18 × 17 mm, up to 2.5 mm thick, cut to fit the Azimuth Peg |
| Screws | | Assortment of M3, M4 and M6 (2× M3 per contact plate) |
| Hook-up wire | | Two wires from the contact plates to the shield |

## AZ contact sensors

The two AZ push rods press against the Azimuth Peg from either side. A steel plate is
screwed onto each side of the Azimuth Peg with two M3 screws: each side face has a step
for the plate to sit on and 2.5 mm holes the M3 screws thread into. The printed peg keeps the two plates electrically
apart.

- Left plate → **D11**, right plate → **D10**. Both inputs use the internal pull-up.
- The push rods are grounded through the mount. When a push rod touches its plate, the
  input goes LOW and the firmware reports `TOUCH L` or `TOUCH R`.

Check each sensor before the first run: short its plate to GND with a wire and watch for
the `TOUCH` line in a serial terminal.

## Licence

The hardware design files (`hardware/`, the STEP and STL files and the Onshape model)
are licensed under the **CERN Open Hardware Licence v2, Strongly Reciprocal**
(CERN-OHL-S-2.0). See [LICENSE](LICENSE). The code in this repository has its own
licences, see the main README.
