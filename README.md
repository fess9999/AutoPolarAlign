# AutoPolarAlign

Automated polar alignment for the JUWEI-17 mount.

## Hardware

- **Arduino Nano** + **CNC Shield v4** — drives 3 stepper motors via A4988/DRV8825 drivers
- Motors coupled to the mount's altitude and azimuth adjustment screws
- USB serial connection to PC

## Software

- `firmware/` — Arduino sketch (motor control, serial protocol)
- `nina-plugin/` — NINA device plugin (exposes the driver as a NINA equipment device)

## How it works

1. NINA plugin connects to the Arduino over serial
2. Three Point Adaptive Alignment (TPAA) runs in NINA and measures polar error
3. Plugin translates correction vectors into motor steps and drives the screws

## Requirements

- NINA (Nighttime Imaging 'N' Astronomy)
- .NET 8 SDK (plugin build)
- Arduino IDE or PlatformIO (firmware build)
