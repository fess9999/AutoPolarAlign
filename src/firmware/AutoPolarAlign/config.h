#pragma once

// ── Pin map (CNC Shield V4 on Arduino Nano) ──────────────────────────────────
// Note: this shield variant has STEP on D5/D6/D7 and DIR on D2/D3/D4
#define PIN_X_STEP   5
#define PIN_X_DIR    2
#define PIN_Y_STEP   6
#define PIN_Y_DIR    3
#define PIN_Z_STEP   7
#define PIN_Z_DIR    4
#define PIN_ENABLE   8   // Active LOW — shared across all DRV8825s
#define PIN_LED     13   // A-axis DIR pin repurposed (A slot empty)

// ── Axis indices ─────────────────────────────────────────────────────────────
#define AXIS_X      0
#define AXIS_Y      1
#define AXIS_Z      2
#define AXIS_COUNT  3

// ── TMC2208 UART (SoftwareSerial, write-only broadcast to all 3 drivers) ─────
#define PIN_TMC_TX   9    // → all three PDN_UART pads
#define PIN_TMC_RX  10    // → same junction (for future reads, unused with DRV8825)

// ── Touch feedback inputs (contact detection) ────────────────────────────────
// Pulled HIGH internally; peg contact pulls pin to GND → LOW = touching
// NOTE: TOUCH_R (D10) reuses PIN_TMC_RX — if TMC2208 UART is ever re-enabled,
// PIN_TMC_RX must be reassigned to a free pin first.
#define PIN_TOUCH_L  11   // AZ-left  screw (X motor) contact
#define PIN_TOUCH_R  10   // AZ-right screw (Y motor) contact

// ── Serial ───────────────────────────────────────────────────────────────────
#define SERIAL_BAUD      115200
#define SERIAL_BUF_SIZE   96

// ── Firmware identity ────────────────────────────────────────────────────────
#define FW_NAME    "APA"
#define FW_VERSION "1.4"   // 1.4: SET AZ_MAP refuses a same-sign pair (y must be -x); TMC commands off (D10 = pad)
                           // 1.3: HOME AZ stops each screw at contact, then preloads both together
                           //      (SET HOME_PRELOAD, kept in EEPROM outside FirmwareConfig)
                           // 1.2: AZ moves report approach/clear steps and screw positions;
                           //      TOUCH/RELEASE carry X/Y positions
                           // 1.1: last backlash direction kept in EEPROM, reported by GET BACKLASH

// ── EEPROM ───────────────────────────────────────────────────────────────────
#define EEPROM_MAGIC      0xA185  // bumped: az_map default changed to -1,+1
#define EEPROM_BASE_ADDR  0

// Last move direction per axis, kept OUTSIDE FirmwareConfig (~42 bytes at EEPROM_BASE_ADDR) so
// adding it did not change the struct layout — a layout change needs an EEPROM_MAGIC bump, which
// resets every setting to defaults. Layout: [EEPROM_DIR_ADDR] = EEPROM_DIR_MAGIC, then one int8
// per axis (+1 / -1 / 0 = unknown). The magic byte tells a blank EEPROM (0xFF = -1 as int8) apart.
#define EEPROM_DIR_ADDR   64
#define EEPROM_DIR_MAGIC  0xD1
// Only ALT (Z) has backlash compensation in use; the AZ screws reverse on nearly every move, so
// persisting X/Y would only spend EEPROM writes.
#define PERSIST_DIR_MASK  (1 << AXIS_Z)

// HOME AZ preload steps (1.3), also outside FirmwareConfig for the same reason: a magic bump would reset
// BACKLASH_Z, AZ_MAP etc. Layout: [EEPROM_PRELOAD_ADDR] = EEPROM_PRELOAD_MAGIC, then an int16.
// A blank or pre-1.3 EEPROM has no magic there and gets DEFAULT_HOME_PRELOAD.
#define EEPROM_PRELOAD_ADDR   72
#define EEPROM_PRELOAD_MAGIC  0xB7

// ── Motion defaults ──────────────────────────────────────────────────────────
#define DEFAULT_SPEED   1500.0f   // steps/sec (full step DRV8825)
#define DEFAULT_ACCEL   2000.0f   // steps/sec²
#define DEFAULT_BACKLASH 0        // steps (0 = disabled)
#define DEFAULT_MICROSTEP_CFG  1  // full step — DRV8825 MS1=MS2=MS3=LOW
#define DEFAULT_AZ_MAP_X           (-1)
#define DEFAULT_AZ_MAP_Y           (+1)
#define DEFAULT_LED_ENABLED        true
#define DEFAULT_MAX_APPROACH_STEPS 20000L  // steps before NOTOUCHED error
#define DEFAULT_ALT_UP_SIGN        (-1)    // -1 = CCW raises alt; verify on mount
// HOME AZ preload (1.3): once BOTH screws touch the peg, both are driven this many more steps into it
// together. The opposing pushes squeeze the peg instead of turning the mount, and load each M6 rod's
// thread flanks toward the peg, so the thread play no longer lets the mount rock after homing.
// Until 1.2 each screw got a 10-step target the moment it touched; AccelStepper decelerates past such a
// target and comes back (2026-12-09 log: 25-36 steps past, then back), so the screw ended having just
// reversed, with its flanks loaded AWAY from the peg.
// Bounded by the reversal clearing seen on 2026-12-09 (~1400 st = all the play on one side).
#define DEFAULT_HOME_PRELOAD       300   // chosen on the bench 2026-12-09 (100 / 200 / 300 tried)
#define HOME_PRELOAD_MAX           5000
