#include "motors.h"
#include "config.h"
#include "eeprom_config.h"
#include "led_fsm.h"
#include <AccelStepper.h>
#include <EEPROM.h>

static AccelStepper sX(AccelStepper::DRIVER, PIN_X_STEP, PIN_X_DIR);
static AccelStepper sY(AccelStepper::DRIVER, PIN_Y_STEP, PIN_Y_DIR);
static AccelStepper sZ(AccelStepper::DRIVER, PIN_Z_STEP, PIN_Z_DIR);
static AccelStepper* steppers[AXIS_COUNT] = { &sX, &sY, &sZ };

struct BacklashState {
    int8_t  last_dir;
    bool    compensating;
    long    backlash_overshoot;
};
static BacklashState bl[AXIS_COUNT];

// ── Remembered direction (EEPROM) ────────────────────────────────────────────
// Until 1.1 last_dir lived only in RAM: zero at boot, cleared by STOP and RESET. The Nano reboots
// on every serial connect, so the first ALT move of each session got no compensation even on a
// real reversal, and the plugin could not tell (AutoPolarAlign pending item 3).

static void dirSave(uint8_t axis) {
    if (!(PERSIST_DIR_MASK & (1 << axis))) return;
    // update() writes only when the byte differs, so this costs a write per direction change,
    // not per move. A write takes ~3.3 ms; callers do it before the move starts stepping.
    EEPROM.update(EEPROM_DIR_ADDR + 1 + axis, (uint8_t)bl[axis].last_dir);
}

static void dirLoad() {
    if (EEPROM.read(EEPROM_DIR_ADDR) != EEPROM_DIR_MAGIC) {   // never written: start unknown
        for (uint8_t i = 0; i < AXIS_COUNT; i++) EEPROM.update(EEPROM_DIR_ADDR + 1 + i, 0);
        EEPROM.update(EEPROM_DIR_ADDR, EEPROM_DIR_MAGIC);
        return;
    }
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        if (!(PERSIST_DIR_MASK & (1 << i))) continue;
        int8_t d = (int8_t)EEPROM.read(EEPROM_DIR_ADDR + 1 + i);
        bl[i].last_dir = (d == 1 || d == -1) ? d : 0;
    }
}

void motorsEnable()  { digitalWrite(PIN_ENABLE, LOW); }
void motorsRelease() { digitalWrite(PIN_ENABLE, HIGH); }

void motorsApplyConfig(uint8_t axis) {
    steppers[axis]->setMaxSpeed(gConfig.speed[axis]);
    steppers[axis]->setAcceleration(gConfig.accel[axis]);
}

void motorsInit() {
    pinMode(PIN_ENABLE, OUTPUT);
    motorsRelease();   // start with drivers disabled; each move command calls motorsEnable()
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        motorsApplyConfig(i);
        steppers[i]->setCurrentPosition(0);
        bl[i] = { 0, false, 0 };
    }
    dirLoad();
}

void motorsUpdate() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) steppers[i]->run();
}

// A stop keeps the remembered direction (until 1.1 it set last_dir = 0): the screw is still
// loaded the way it was last driven, so the next reversal still needs compensation. A stop part-
// way through the dead travel leaves the slack only partly taken up, which makes the next move's
// compensation off by that part once — noise the plugin's backlash learner absorbs.
void motorsStopAll() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->setCurrentPosition(steppers[i]->currentPosition());
        bl[i].compensating = false;
    }
}

void motorsStopAxis(uint8_t axis) {
    steppers[axis]->setCurrentPosition(steppers[axis]->currentPosition());
    bl[axis].compensating = false;
}

// RESET zeroes the position counters only; the remembered direction is physical state and stays.
void motorsResetPositions() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->setCurrentPosition(0);
    }
}

void motorsMove(uint8_t axis, long steps) {
    if (steps == 0) return;
    int8_t dir = (steps > 0) ? +1 : -1;

    if (gConfig.backlash[axis] > 0 && bl[axis].last_dir != 0 && dir != bl[axis].last_dir) {
        long combined = steps + (long)gConfig.backlash[axis] * dir;
        bl[axis].backlash_overshoot = (long)gConfig.backlash[axis] * dir;
        bl[axis].compensating       = true;
        steppers[axis]->move(combined);
    } else {
        bl[axis].backlash_overshoot = 0;
        bl[axis].compensating       = false;
        steppers[axis]->move(steps);
    }
    if (bl[axis].last_dir != dir) {
        bl[axis].last_dir = dir;
        dirSave(axis);
    }
}

bool motorsBacklashCheck(uint8_t axis) {
    if (bl[axis].compensating) {
        steppers[axis]->setCurrentPosition(
            steppers[axis]->currentPosition() - bl[axis].backlash_overshoot);
        bl[axis].compensating       = false;
        bl[axis].backlash_overshoot = 0;
    }
    return true;
}

long motorsGetPos(uint8_t axis) { return steppers[axis]->currentPosition(); }

bool motorsIsRunning(uint8_t axis) { return steppers[axis]->distanceToGo() != 0; }

int8_t motorsGetLastDir(uint8_t axis) { return bl[axis].last_dir; }

void motorsSetLastDir(uint8_t axis, int8_t dir) {
    bl[axis].last_dir = dir;
    dirSave(axis);
}
