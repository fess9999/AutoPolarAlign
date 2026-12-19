# Hardware

Printed parts that put three worm-gear steppers on the polar-alignment screws of a
**JUWEI-17** mount. They are made for that mount's head. On another mount, start from
the Onshape model and adapt it.

**Nothing on the mount is drilled or modified.** You take off the altitude knob and the two
azimuth push bolts, and keep them: put them back and the mount is stock again.

Parts cost about €150 in 2026: the controller kit about €10, three motors about €100, plus
the power supply, brass, Kapton, screws and about 0.4 kg of PETG.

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
| [Releases](https://github.com/fess9999/AutoPolarAlign/releases) | `AutoPolarAlign-hardware-v1.2-stl.zip`: one STL per printed part, in mm, already in print orientation |

The STLs are only on the release page because they are large (75 MB). File names
end in the quantity to print, e.g. `az-coupler_x2`. Each STL is already turned to print,
flat face on the bed, so it can go straight into the slicer.

## Printed parts

PETG, 15 % infill. Load-bearing parts get 8 walls (perimeters), the rest 4. The largest
parts, the Upper Link (191 mm) and the brackets (165 mm), need a print bed of at least 200 mm.

| Part | Qty | Walls | Infill | Notes |
|---|---|---|---|---|
| Left Bracket | 1 | 8 | 15 % | The STL lies with its long arm flat on the bed, 66 mm tall. The prototype was printed on its other big face, which needs supports under the whole arm |
| Right Bracket | 1 | 8 | 15 % | As the Left Bracket |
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
| Peg Washer | 1 | 8 | **100 %** | Goes over the foot of the azimuth peg. Its two splitters sit in the gaps between the contact pads. See [step 2](#2-the-azimuth-peg-and-its-contact-pads) |

Use PETG, not PLA. PLA creeps under steady screw load and softens in the sun.

Some parts need supports and some don't. Check each one in your slicer's preview and decide.

The model also contains parts you do **not** print. They are there for fit only: the
JUWEI-17 head, its central Pin, Alt Axis, Alt Shaft, the motor shafts and the Azimuth Peg.
The peg is the steel one from your tripod or pier, fitted with contact pads (see
[step 2](#2-the-azimuth-peg-and-its-contact-pads)).

## Bought parts

The links are examples of what was bought for this build in 2026. Listings change, so
check the description, not just the link.

| Part | Qty | Notes |
|---|---|---|
| CNC Shield V4 + Arduino Nano 3.0 + 3× DRV8825 | 1 kit | Sold as one kit, about €10 in 2026 ([example source](https://www.aliexpress.com/item/1005009968102457.html): pick the **"DRV8825 Kit"** option, not A4988). CH340 Nano clones are fine. Set the DRV8825 Vref before connecting the motors (main README) |
| 5840-42BY worm-gear stepper, **200:1, single shaft** | 3 | NEMA 17, **1.3 A** rated current, max 7 N·m, rated 12–24 V but run at 12 V here. Output shaft **8 mm with a flat** (D-shaft), about 15 mm long. The gearbox face has **M4** threaded holes. They come with a cable with bare ends. Two for AZ, one for ALT. About €33 each in 2026 ([example source](https://www.aliexpress.com/item/1005009935366305.html): pick **"Single shaft"** and **"Gearbox ratio 200"**. The listing photo shows 1:50, and the plugin's defaults assume 200:1) |
| 12 V power supply | 1 | **12 V, 3 A**, plug **5.5 × 2.1 mm, centre positive** (the shield's barrel jack). 12 V only: the shield is not rated above it |
| USB cable | 1 | For the Nano: Mini-B on the usual Nano 3.0. The housing's USB cut-out fits a Mini-B Nano; a USB-C Nano needs a changed wall |
| Dupont connectors | 3 × 4-pin, 3 × 1-pin | **Female** housings with crimp pins, to plug the motor cables, the two pad wires and the ground wire onto the shield's pin headers |
| AZ push rods | 2 | M6 stainless threaded rod, cut to about 50 mm. They replace the mount's own azimuth push bolts |
| Brass strip | 1 | 25 mm wide, 0.25–0.3 mm thick. Makes the two contact pads |
| Kapton (polyimide) tape | 1 roll | About 30 mm wide, silicone adhesive. Insulates the pads from the steel peg |
| Epoxy and heat-shrink tube | | Epoxy holds the pads on the peg; heat-shrink bands hold them while it sets |
| Screws, nuts, washers | | See [Fasteners](#fasteners) |
| Hook-up wire | | Two wires from the contact pads to the shield, one ground wire to the mount, with a ring terminal for an M6 bolt |
| Grease | | A little, for the motor plates' dovetails |

**Tools:** a multimeter (Vref, the power-link test, the ground path), a soldering iron, a
Dupont crimp tool, a heat gun or lighter for the heat-shrink, a hacksaw and file (push rods,
pads), and hex keys for M3–M6 screws plus 2 mm for the M4 grub screws.

## Fasteners

The printed parts have **modelled threads**: nearly every screw goes straight into the
plastic, with no inserts. Every screw is **countersunk** except the four bracket bolts
(socket caps) and the couplers' grub screws. Lengths are measured from the model.

| Joint | Fastener | Head | Qty |
|---|---|---|---|
| Brackets → mount head | M6 × 20, with a washer and nut. Two per bracket; the heads sit in the bracket's counterbores | Socket cap | 4 |
| Bottom Link → brackets | M6 × 12 | Countersunk | 4 |
| Upper Link → brackets | M6 × 20, M6 × 12 and M6 × 8 on each side (the link is a different thickness at each hole) | Countersunk | 6 |
| Motor → Az / Alt Motor Plate | M4 × 10 into the gearbox's M4 threaded holes | Countersunk | 12 (4 per motor) |
| Alt Motor Plate → Alt Motor Support | M4 × 12, 3 per side | Countersunk | 6 |
| Alt Motor Support → mount | The two **printed Alt Bolts** (M7.8 × 0.75, made to fit the mount's own thread) | – | 2 |
| Az Coupler: motor shaft and push rod | M4 grub screws, about 4–5 mm | Grub | 4 (2 per coupler) |
| Alt Coupler: motor shaft and alt axis | M4 grub screws, about 6 mm (motor side) and 4 mm (axis side) | Grub | 2 |
| CNC Plate → brackets | M4 × 10 | Countersunk | 4 |
| Nano + shield → CNC Plate | M3 × 6 into the plate's bosses | Countersunk | up to 5 |
| Left / Right Wall → CNC Plate and CNC Cover | M3 × 8 | Countersunk | 8 |
| CNC Cover → brackets | M3 × 10 | Countersunk | 4 |

## Assembly

Stand where you would polar-align by hand: **at the push-bolt side, facing north**. *Left*
and *right* below are as seen from there: the left screw is motor **X**, the right one
motor **Y**. Follow this order; the wiring has to go in before the housing closes.

### 1. Prepare the mount

Remove the altitude knob and the two azimuth push bolts. Keep them to restore the mount.
The knob is held by a grub screw: loosen it and pull the knob off the axis.

### 2. The azimuth peg and its contact pads

![The azimuth peg with its two brass contact pads](images/photo-azimuth-peg.jpg)

The two push rods press against the azimuth peg from either side. The peg is not part of
the mount: it screws into the tripod or pier, or its mount adapter. On this build it is a
steel peg 8 mm across and 30 mm long, with an M6 thread. Yours depends on your tripod or
adapter, and the pads below are sized for 8 mm. A brass pad on each side of the peg is the
contact. Do this first, while the peg is easy to reach:

1. Wrap the peg in Kapton tape, straight round.
2. Cut two pads from the brass strip, about 11 mm × 25 mm (around the peg × along it, the
   full width of the strip). 25 mm suits this build's peg: on another pier or tripod, check
   that the pads cover the height where the push rods meet your peg. Curve each into a
   shell that wraps about **150°** of the peg, leaving two gaps of about 2 mm between them,
   front and back. File the edges smooth. Solder a wire to each pad.
3. Slide the printed **Peg Washer** over the foot of the peg. Its two **splitters** fit in
   the gaps: they position the pads and keep them apart. It also catches a pad if the glue
   ever lets go under the push rod, so a loose pad can't drop and short.
4. Fit the pads left and right, where the push rods meet the peg. Leave the Kapton at least
   2.5 mm proud of every brass edge, so a push rod can never touch bare steel.
5. Glue the pads with epoxy and hold them with heat-shrink bands while it sets. The bands
   can stay on afterwards, but keep them **off the area where the push rods press**: the rod
   must meet bare brass.

### 3. Brackets, links and the ground wire

1. Fit the Left and Right Bracket to the head with **4 × M6 × 20**, a washer and nut on each.
   They go through holes the JUWEI-17 head already has: no drilling.
2. Put the **ground wire's ring terminal under one of these bolts**. It is the return path
   for the contact sensors: push rod → mount → bracket bolt → shield GND.
3. Fit the Bottom Link (4 × M6 × 12) and the Upper Link (6 screws, see
   [Fasteners](#fasteners)).

### 4. The board

1. **Break the shield's 12 V feed to the Nano** before the Nano goes on. The shield
   powers the Nano from the motor supply through a small regulator. If that regulator fails
   it puts 12 V on the Nano and kills it (it happened to the first Nano in this build). What
   to remove depends on the board: on this build it was most likely the small SMD diode
   beside the barrel jack. The test is what counts. **First without the Nano:** with 12 V
   connected, the Nano socket's **5V** and **VIN** pins must both read 0 V to GND. Then fit
   the Nano and check again with USB unplugged: its 5V pin reads 0 V and its power LED stays
   off. The Nano then runs from USB only.
2. Remove all three microstep jumpers under each driver (full step).
3. Set each DRV8825's current limit **before connecting a motor**: Vref = 0.65 V for the
   1.3 A motors (see the main README).
4. Flash the firmware now, on the bench over USB (main README, *Firmware*). PinTest, the
   pad-check sketch, is optional: the plugin's panel checks the pads too.
5. Fit the CNC Plate to the brackets (4 × M4 × 10), and the Nano and shield onto its bosses.

### 5. Push rods and AZ motors

![AZ drive: motor shaft, coupler, push rod](images/assembly-az-drive.png)

1. Screw each **M6 push rod** into the mount's azimuth push-bolt hole, where the original
   bolt was, until its tip is close to its pad. Round or chamfer the sawn tips first, so they
   don't dig into the brass.
2. Fit a motor to each **Az Motor Plate** (4 × M4 × 10).
3. Slide each motor plate into its bracket's **dovetail**, with a little grease. As the rod
   screws in and out (1 mm per turn), the motor slides with it. There is about 15 mm of
   travel, and the motor has torque to spare.

   ![The Az Motor Plate's dovetail in the bracket](images/assembly-az-dovetail.png)

4. Fit an **Az Coupler** between the motor shaft and the rod. Tighten its two M4 grub
   screws, one on the shaft and one on the rod, through the hole in the bracket.

   ![The Az Coupler's two grub screws](images/assembly-az-coupler-grubs.png)

5. Run the motor cables through the channels inside the brackets.
6. **Check the ground path with a meter:** continuity from each push rod to the ground
   wire's free end. If there is none, the coating on the mount is in the way: scrape it to
   bare metal under the ring terminal and washer (step 3). Without this path the contact
   pads never see the rods, and homing has nothing to stop it.

### 6. ALT motor

![The mount's altitude axis](images/assembly-alt-axis.png)

The grey cylinder is the mount's own altitude adjustment axis, where the knob was.

1. Fit the **Alt Coupler** on the axis. The motor shaft goes into its other end.

   ![Alt Coupler on the axis, with the motor shaft](images/assembly-alt-coupler.png)

2. Fit the ALT motor to the **Alt Motor Plate** (4 × M4 × 10), and the plate to the **Alt
   Motor Support** (6 × M4 × 12 countersunk, 3 per side).
3. Fix the support to the mount with the two printed **Alt Bolts** (1 in the picture),
   screwed into the threaded holes beside the axis. On a stock JUWEI-17 these holes are
   empty. Hand tight is enough.

   ![Alt Motor Support (2) and the two printed Alt Bolts (1)](images/assembly-alt-support.png)

4. Tighten the coupler's grub screws through the openings on top of the support (4). The
   ALT motor doesn't slide; the whole assembly tilts a little as the axis turns, which is
   normal.

   ![Alt Motor Plate screws (3) and the grub-screw openings (4)](images/assembly-alt-plate.png)

### 7. Wiring

| From | To |
|---|---|
| Left AZ motor | Shield **X** motor header |
| Right AZ motor | Shield **Y** motor header |
| ALT motor | Shield **Z** motor header |
| Left pad wire | **Z+ or Z−** pin of the end-stop header (both are **D11**) |
| Right pad wire | **Y+ or Y−** pin of the end-stop header (both are **D10**) |
| Ground wire (from the bracket bolt) | The end-stop header's **GND** row |
| 12 V supply | The shield's barrel jack |
| Nano USB (Mini-B) | The imaging PC, directly or through a hub |

The end-stop header is the yellow two-row header marked `D12 D13 X+ X- Y+ Y- Z+ Z-`, with
GND in the second row. X+/X− (D9) is not used. Leave about **1 cm of slack** in each pad
wire between the peg and the housing.

On this build the motors' cables worked as they came, plugged straight onto the shield's
4-pin headers: no pins moved, no coils swapped. That depends on the motors and their
cables. A stepper has two coils, and each coil's two wires must sit side by side on the
header. A meter finds the pairs: a few ohms between the two wires of one coil, open circuit
between coils. Which way the motors turn is set in software in
[first setup](../README.md#first-setup) step 3. The one case software can't fix: both AZ
screws must move towards the peg on the same jog button. If the right one goes the other
way, switch off the 12 V and swap the two wires of one coil on its plug.

### 8. Test, then close

Power up and go through [First setup](../README.md#first-setup) steps 1–5 in the main
README, with the housing still open: the pad wires, ground and motor directions are easy to
fix now. Step 6 needs the scope on and a clear sky, and can still mean swapping the X and Y
plugs, so leave the cover off until it has passed, or be ready to open it again.
Then fit the Left and Right Wall (8 × M3 × 8) and the CNC Cover (4 × M3 × 10).

### Using it

- Leave the mount's **azimuth lock slightly tight**: the motors have plenty of torque. The
  **altitude lock** stays hand tight.
- Rough-align by eye or with the panel's jog buttons: the azimuth should start within
  **2–3°** of the pole. The altitude can start anywhere within its screw's range.
- Brass tarnishes outdoors. If the touches start to flicker, clean the pads or wipe on a
  little contact grease.

## Licence

The hardware design files (`hardware/`, the STEP and STL files and the Onshape model)
are licensed under the **CERN Open Hardware Licence v2, Strongly Reciprocal**
(CERN-OHL-S-2.0). See [LICENSE](LICENSE). The code in this repository has its own
licences, see the main README.
