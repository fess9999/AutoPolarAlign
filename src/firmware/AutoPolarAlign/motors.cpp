#include "motors.h"
#include "config.h"
#include "eeprom_config.h"
#include "led_fsm.h"
#include <AccelStepper.h>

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
}

void motorsUpdate() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) steppers[i]->run();
}

void motorsStopAll() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->setCurrentPosition(steppers[i]->currentPosition());
        bl[i].compensating = false;
        bl[i].last_dir     = 0;
    }
}

void motorsStopAxis(uint8_t axis) {
    steppers[axis]->setCurrentPosition(steppers[axis]->currentPosition());
    bl[axis].compensating = false;
    bl[axis].last_dir     = 0;
}

void motorsResetPositions() {
    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        steppers[i]->setCurrentPosition(0);
        bl[i].last_dir = 0;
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
    bl[axis].last_dir = dir;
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

void motorsSetSpeed(uint8_t axis, float speed) { steppers[axis]->setMaxSpeed(speed); }
