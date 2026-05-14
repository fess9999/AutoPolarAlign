#include "motors.h"
#include "config.h"
#include "eeprom_config.h"
#include "led_fsm.h"
#include <AccelStepper.h>

// ── Stepper instances ─────────────────────────────────────────────────────────
static AccelStepper sX(AccelStepper::DRIVER, PIN_X_STEP, PIN_X_DIR);
static AccelStepper sY(AccelStepper::DRIVER, PIN_Y_STEP, PIN_Y_DIR);
static AccelStepper sZ(AccelStepper::DRIVER, PIN_Z_STEP, PIN_Z_DIR);
static AccelStepper* steppers[AXIS_COUNT] = { &sX, &sY, &sZ };

// ── Backlash state ────────────────────────────────────────────────────────────
struct BacklashState {
    int8_t  last_dir;           // +1, -1, 0 (unknown)
    bool    compensating;
    long    backlash_overshoot; // steps added to combined move, subtracted after
};
static BacklashState bl[AXIS_COUNT];

// ── Enable/release ────────────────────────────────────────────────────────────
void motorsEnable()  { digitalWrite(PIN_ENABLE, LOW); }
void motorsRelease() { digitalWrite(PIN_ENABLE, HIGH); }

// ── Apply config to a stepper ─────────────────────────────────────────────────
void motorsApplyConfig(uint8_t axis) {
    steppers[axis]->setMaxSpeed(gConfig.speed[axis]);
    steppers[axis]->setAcceleration(gConfig.accel[axis]);
}

// ── Init ──────────────────────────────────────────────────────────────────────
void motorsInit() {
    pinMode(PIN_ENABLE, OUTPUT);
    motorsEnable(); // force enable at boot for diagnostics

    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        motorsApplyConfig(i);
        steppers[i]->setCurrentPosition(0);
        bl[i] = { 0, false, 0 };
    }
}

// ── Update (call every loop) ──────────────────────────────────────────────────
void motorsUpdate() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->run();
    }
}

// ── Immediate stop ────────────────────────────────────────────────────────────
void motorsStopAll() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->setCurrentPosition(steppers[i]->currentPosition());
        bl[i].compensating = false;
        bl[i].last_dir     = 0; // direction unknown after forced stop
    }
}

// ── Reset positions ───────────────────────────────────────────────────────────
void motorsResetPositions() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->setCurrentPosition(0);
        bl[i].last_dir = 0; // direction unknown after reset
    }
}

// ── Relative move with backlash compensation ──────────────────────────────────
// Backlash is folded into a single combined move — no pause or speed change.
// After the move, position is corrected by subtracting the backlash overshoot.
void motorsMove(uint8_t axis, long steps) {
    if (steps == 0) return;

    int8_t dir = (steps > 0) ? +1 : -1;

    if (gConfig.backlash[axis] > 0 && bl[axis].last_dir != 0 && dir != bl[axis].last_dir) {
        // Direction reversal — combine backlash + real move into one smooth move
        long combined = steps + (long)gConfig.backlash[axis] * dir;
        bl[axis].backlash_overshoot = (long)gConfig.backlash[axis] * dir;
        bl[axis].compensating       = true;
        steppers[axis]->move(combined);
    } else {
        bl[axis].backlash_overshoot = 0;
        bl[axis].compensating       = false;
        steppers[axis]->move(steps);
    }
    bl[axis].last_dir = dir;
}

// ── Backlash check (called by motion tracker on distanceToGo() == 0) ─────────
bool motorsBacklashCheck(uint8_t axis) {
    if (bl[axis].compensating) {
        // Correct position counter — remove the backlash overshoot
        steppers[axis]->setCurrentPosition(
            steppers[axis]->currentPosition() - bl[axis].backlash_overshoot
        );
        bl[axis].compensating       = false;
        bl[axis].backlash_overshoot = 0;
    }
    return true; // always done — single combined move
}

// ── Position queries ──────────────────────────────────────────────────────────
long motorsGetPos(uint8_t axis) {
    return steppers[axis]->currentPosition();
}

long motorsGetAzPos() {
    // AZ position derived from X motor (canonical AZ reference)
    if (gConfig.az_map_x == 0) return 0;
    return steppers[AXIS_X]->currentPosition() / gConfig.az_map_x;
}

bool motorsIsRunning(uint8_t axis) {
    return steppers[axis]->distanceToGo() != 0;
}
