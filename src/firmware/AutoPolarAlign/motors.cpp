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
    int8_t  last_dir;      // +1, -1, 0 (unknown)
    bool    compensating;
    long    target_after;  // real move steps, queued during compensation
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
    motorsRelease(); // disabled at boot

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
void motorsMove(uint8_t axis, long steps) {
    if (steps == 0) return;

    int8_t dir = (steps > 0) ? +1 : -1;

    if (gConfig.backlash[axis] > 0 && bl[axis].last_dir != 0 && dir != bl[axis].last_dir) {
        // Direction reversal — inject backlash first
        bl[axis].target_after = steps;
        bl[axis].compensating = true;
        steppers[axis]->setMaxSpeed(gConfig.backlash_speed[axis]);
        steppers[axis]->move((long)gConfig.backlash[axis] * dir);
        ledSetState(LED_BACKLASH);
    } else {
        bl[axis].last_dir     = dir;
        bl[axis].compensating = false;
        steppers[axis]->move(steps);
    }
}

// ── Backlash check (called by motion tracker on distanceToGo() == 0) ─────────
bool motorsBacklashCheck(uint8_t axis) {
    if (bl[axis].compensating) {
        // Backlash injection done — issue the real move at normal speed
        steppers[axis]->setMaxSpeed(gConfig.speed[axis]);
        bl[axis].last_dir     = (bl[axis].target_after > 0) ? +1 : -1;
        bl[axis].compensating = false;
        steppers[axis]->move(bl[axis].target_after);
        return false; // not done yet
    }
    return true; // genuinely done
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
