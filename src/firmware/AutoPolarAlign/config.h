#pragma once

// ── Pin map (CNC Shield V4 on Arduino Nano) ──────────────────────────────────
#define PIN_X_STEP   2
#define PIN_X_DIR    5
#define PIN_Y_STEP   3
#define PIN_Y_DIR    6
#define PIN_Z_STEP   4
#define PIN_Z_DIR    7
#define PIN_ENABLE   8   // Active LOW — shared across all DRV8825s
#define PIN_LED     13   // A-axis DIR pin repurposed (A slot empty)

// ── Axis indices ─────────────────────────────────────────────────────────────
#define AXIS_X      0
#define AXIS_Y      1
#define AXIS_Z      2
#define AXIS_COUNT  3

// ── Serial ───────────────────────────────────────────────────────────────────
#define SERIAL_BAUD      115200
#define SERIAL_BUF_SIZE   96

// ── Firmware identity ────────────────────────────────────────────────────────
#define FW_NAME    "APA"
#define FW_VERSION "1.0"

// ── EEPROM ───────────────────────────────────────────────────────────────────
#define EEPROM_MAGIC      0xA17C
#define EEPROM_BASE_ADDR  0

// ── Motion defaults ──────────────────────────────────────────────────────────
#define DEFAULT_SPEED          200.0f   // steps/sec
#define DEFAULT_ACCEL          100.0f   // steps/sec²
#define DEFAULT_BACKLASH_SPEED 400.0f   // steps/sec during backlash injection
#define DEFAULT_BACKLASH       0        // steps (0 = disabled)
#define DEFAULT_MICROSTEP_CFG  16
#define DEFAULT_AZ_MAP_X       (+1)
#define DEFAULT_AZ_MAP_Y       (-1)
#define DEFAULT_LED_ENABLED    true
