#include "motion_tracker.h"
#include "config.h"
#include "motors.h"
#include "led_fsm.h"
#include <Arduino.h>
#include <string.h>

// ── Logical axis positions ────────────────────────────────────────────────────
// Accumulates only real mount movement: push steps for AZ (approach excluded),
// net steps for ALT (backlash overshoot excluded via motorsBacklashCheck).

static long logicalAzPos = 0;

long motionGetLogicalAzPos()     { return logicalAzPos; }
void motionResetLogicalPositions() { logicalAzPos = 0; }

// ── Standard move slot (gMove) ────────────────────────────────────────────────

struct MoveSlot {
    bool    active;
    uint8_t axes_mask;
    uint8_t axes_done;
    char    done_label[12];
    bool    seek_mode;
    uint8_t seek_axis;
    uint8_t seek_pin;
    bool    include_pos;   // if true, append :<pos> to DONE response
    uint8_t pos_axis;      // axis to read for include_pos
};

static MoveSlot gMove = { false, 0, 0, "", false, 0, 0, false, 0 };

void motionStart(uint8_t axes_mask, const char* done_label) {
    gMove.active      = true;
    gMove.axes_mask   = axes_mask;
    gMove.axes_done   = 0;
    gMove.seek_mode   = false;
    gMove.seek_axis   = 0;
    gMove.seek_pin    = 0;
    gMove.include_pos = false;
    gMove.pos_axis    = 0;
    strncpy(gMove.done_label, done_label, sizeof(gMove.done_label) - 1);
    gMove.done_label[sizeof(gMove.done_label) - 1] = '\0';
}

void motionStartWithPos(uint8_t axes_mask, const char* done_label, uint8_t pos_axis) {
    motionStart(axes_mask, done_label);
    gMove.include_pos = true;
    gMove.pos_axis    = pos_axis;
}

void motionStartSeek(uint8_t axis, uint8_t touch_pin) {
    gMove.active        = true;
    gMove.axes_mask     = 1 << axis;
    gMove.axes_done     = 0;
    gMove.seek_mode     = true;
    gMove.seek_axis     = axis;
    gMove.seek_pin      = touch_pin;
    gMove.include_pos   = false;
    gMove.pos_axis      = 0;
    gMove.done_label[0] = '\0';
}

// ── Directed AZ move slot (gAzDir) — MOVE AZ L/R ─────────────────────────────

enum AzDirPhase : uint8_t {
    AZ_DIR_IDLE     = 0,
    AZ_DIR_APPROACH = 1,  // both motors running; waiting for contact on push side
    AZ_DIR_PUSH     = 2,  // contact made; counting logical steps on push motor
};

struct AzDirectedMove {
    bool       active;
    AzDirPhase phase;

    uint8_t    pushAxis;          // motor that extends/pushes the rod
    uint8_t    retractAxis;       // motor that retracts throughout
    uint8_t    contactPin;        // touch pin that signals push-motor contact
    uint8_t    guardrailPin;      // touch pin on retract side (safety)

    int8_t     pushSign;          // +1 or -1 — push direction
    int8_t     retractSign;       // +1 or -1 — retract direction

    long       logicalStepsTarget; // steps to push after contact
    long       pushStartPos;       // push-axis position at moment of contact
    long       approachTarget;     // absolute target for push motor in approach phase

    bool       guardrailActive;   // true while push motor is paused for guardrail
    bool       guardrailArmed;    // becomes true once guardrailPin has been seen HIGH
    long       pausedRemaining;   // logical steps left when guardrail fired

    char       dirLabel;          // 'L' or 'R' for DONE response
};

static AzDirectedMove gAzDir = { false };

// ── AZ home slot (gHomeAz) — HOME AZ ─────────────────────────────────────────

struct HomeAzMove {
    bool active;
    bool xTouched;   // X axis has made contact
    bool yTouched;   // Y axis has made contact
};

static HomeAzMove gHomeAz = { false };

void motionStartHomeAz(bool xTouched, bool yTouched) {
    gHomeAz.active   = true;
    gHomeAz.xTouched = xTouched;
    gHomeAz.yTouched = yTouched;
}

void motionStartAzDir(uint8_t pushAxis,    uint8_t retractAxis,
                      uint8_t contactPin,  uint8_t guardrailPin,
                      int8_t  pushSign,    int8_t  retractSign,
                      long    logicalSteps, char    dirLabel,
                      long    approachTarget)
{
    gAzDir.active             = true;
    gAzDir.phase              = AZ_DIR_APPROACH;
    gAzDir.pushAxis           = pushAxis;
    gAzDir.retractAxis        = retractAxis;
    gAzDir.contactPin         = contactPin;
    gAzDir.guardrailPin       = guardrailPin;
    gAzDir.pushSign           = pushSign;
    gAzDir.retractSign        = retractSign;
    gAzDir.logicalStepsTarget = logicalSteps;
    gAzDir.pushStartPos       = 0;
    gAzDir.approachTarget     = approachTarget;
    gAzDir.guardrailActive    = false;
    gAzDir.guardrailArmed     = (digitalRead(guardrailPin) == HIGH); // arm immediately if not touching
    gAzDir.pausedRemaining    = 0;
    gAzDir.dirLabel           = dirLabel;
}

// ── AzDir state machine ───────────────────────────────────────────────────────

static void motionUpdateAzDir() {
    if (!gAzDir.active) return;

    bool contact   = (digitalRead(gAzDir.contactPin)   == LOW);
    bool guardrail = (digitalRead(gAzDir.guardrailPin) == LOW);

    // Arm guardrail once the retract pin has gone HIGH at least once.
    // This prevents the initial contact state (both screws at rod after homing)
    // from falsely triggering the guardrail before the retract motor backs off.
    if (!gAzDir.guardrailArmed && !guardrail) {
        gAzDir.guardrailArmed = true;
    }

    // ── APPROACH phase ────────────────────────────────────────────────────────
    if (gAzDir.phase == AZ_DIR_APPROACH) {

        // Guardrail: retract-side screw is unexpectedly at contact — pause push motor
        if (gAzDir.guardrailArmed) {
            if (guardrail && !gAzDir.guardrailActive) {
                motorsStopAxis(gAzDir.pushAxis);
                gAzDir.guardrailActive = true;
            } else if (!guardrail && gAzDir.guardrailActive) {
                // Guardrail cleared: resume push motor toward approach target
                long remaining = gAzDir.approachTarget - motorsGetPos(gAzDir.pushAxis);
                if (remaining != 0)
                    motorsMove(gAzDir.pushAxis, remaining);
                gAzDir.guardrailActive = false;
            }
        }

        // Contact detection (only when not paused for guardrail)
        if (!gAzDir.guardrailActive && contact) {
            // Push motor has reached the rod — transition to PUSH phase.
            // Do NOT stop the motor; record position and redirect it to push
            // exactly logicalStepsTarget more steps from this contact point.
            gAzDir.pushStartPos    = motorsGetPos(gAzDir.pushAxis);
            gAzDir.phase           = AZ_DIR_PUSH;
            gAzDir.guardrailActive = false;
            gAzDir.guardrailArmed  = true; // always armed for push phase

            // Push motor: exactly logicalStepsTarget steps from contact point
            motorsMove(gAzDir.pushAxis,
                       (long)gAzDir.logicalStepsTarget * gAzDir.pushSign);

            // Retract motor: redirect to retract logicalStepsTarget more steps
            // (the approach move is cancelled; retract continues through push phase)
            motorsMove(gAzDir.retractAxis,
                       (long)gAzDir.logicalStepsTarget * gAzDir.retractSign);
            return;
        }

        // Approach timeout: push motor ran out of steps without making contact.
        // If a concurrent ALT move is running, kill it too — we won't send its
        // DONE so the plugin must not wait for it (it throws on ERROR:AZ:NOTOUCHED).
        if (!gAzDir.guardrailActive && !motorsIsRunning(gAzDir.pushAxis)) {
            Serial.println(F("ERROR:AZ:NOTOUCHED"));
            if (gMove.active) {
                motorsStopAll();        // stops retract axis and Z together
                gMove.active = false;   // suppress orphaned DONE:ALT
            } else {
                motorsStopAxis(gAzDir.retractAxis);
            }
            gAzDir.active = false;
            motorsRelease();
            ledSetState(LED_IDLE);
        }
        return;
    }

    // ── PUSH phase ────────────────────────────────────────────────────────────
    if (gAzDir.phase == AZ_DIR_PUSH) {

        // Guardrail: retract-side unexpectedly re-contacts — pause push
        if (guardrail && !gAzDir.guardrailActive) {
            long pushed = (motorsGetPos(gAzDir.pushAxis) - gAzDir.pushStartPos)
                          * (long)gAzDir.pushSign;
            gAzDir.pausedRemaining = gAzDir.logicalStepsTarget - pushed;
            motorsStopAxis(gAzDir.pushAxis);
            gAzDir.guardrailActive = true;
        } else if (!guardrail && gAzDir.guardrailActive) {
            // Guardrail cleared: resume remaining push steps
            if (gAzDir.pausedRemaining > 0)
                motorsMove(gAzDir.pushAxis,
                           gAzDir.pausedRemaining * (long)gAzDir.pushSign);
            gAzDir.guardrailActive = false;
        }

        // Completion: both motors stopped and no guardrail active
        if (!gAzDir.guardrailActive
            && !motorsIsRunning(gAzDir.pushAxis)
            && !motorsIsRunning(gAzDir.retractAxis))
        {
            motorsBacklashCheck(gAzDir.pushAxis);
            motorsBacklashCheck(gAzDir.retractAxis);

            // Accumulate logical AZ: push steps only, approach excluded.
            // L = positive, R = negative — so dAz > 0 when moving L,
            // matching the simulator's convention: _azError -= dAz/coeff
            // with positive azError requiring L correction.
            logicalAzPos += (gAzDir.dirLabel == 'L' ? +1L : -1L)
                            * (long)gAzDir.logicalStepsTarget;

            Serial.print(F("DONE:AZ:"));
            Serial.print(gAzDir.dirLabel);
            Serial.print(':');
            Serial.println(logicalAzPos);
            gAzDir.active = false;
            // Only release if gMove (ALT) is also done — shared ENABLE pin kills all motors
            if (!gMove.active) {
                motorsRelease();
                ledSetState(LED_IDLE);
            }
        }
    }
}

// ── AZ home state machine ─────────────────────────────────────────────────────

static void motionUpdateHomeAz() {
    if (!gHomeAz.active) return;

    bool touchL = (digitalRead(PIN_TOUCH_L) == LOW);
    bool touchR = (digitalRead(PIN_TOUCH_R) == LOW);

    // Latch each axis the moment its pin fires; stop motor immediately.
    if (!gHomeAz.xTouched && touchL) {
        motorsStopAxis(AXIS_X);
        gHomeAz.xTouched = true;
    }
    if (!gHomeAz.yTouched && touchR) {
        motorsStopAxis(AXIS_Y);
        gHomeAz.yTouched = true;
    }

    // Timeout: motor ran out of steps without contact.
    if (!gHomeAz.xTouched && !motorsIsRunning(AXIS_X)) {
        Serial.println(F("ERROR:HOME:AZ:NOTOUCHED"));
        motorsStopAxis(AXIS_Y);
        gHomeAz.active = false;
        motorsRelease();
        ledSetState(LED_IDLE);
        return;
    }
    if (!gHomeAz.yTouched && !motorsIsRunning(AXIS_Y)) {
        Serial.println(F("ERROR:HOME:AZ:NOTOUCHED"));
        motorsStopAxis(AXIS_X);
        gHomeAz.active = false;
        motorsRelease();
        ledSetState(LED_IDLE);
        return;
    }

    // Success: both axes at contact.
    if (gHomeAz.xTouched && gHomeAz.yTouched) {
        Serial.print(F("DONE:HOME:AZ:X:"));
        Serial.print(motorsGetPos(AXIS_X));
        Serial.print(F(":Y:"));
        Serial.println(motorsGetPos(AXIS_Y));
        gHomeAz.active = false;
        motorsRelease();
        ledSetState(LED_IDLE);
    }
}

// ── Standard motion update ────────────────────────────────────────────────────

void motionUpdate() {
    // Run independent state machines
    motionUpdateHomeAz();
    motionUpdateAzDir();

    if (!gMove.active) return;

    // SEEK mode: stop on touch and report position
    if (gMove.seek_mode) {
        if (digitalRead(gMove.seek_pin) == LOW) {
            motorsStopAll();
            Serial.print(F("DONE:SEEK:"));
            Serial.print((char)(gMove.seek_axis == AXIS_X ? 'X' : 'Y'));
            Serial.print(':');
            Serial.println(motorsGetPos(gMove.seek_axis));
            gMove.active = false;
            motorsRelease();
            ledSetState(LED_IDLE);
            return;
        }
    }

    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        uint8_t bit = 1 << i;
        if (!(gMove.axes_mask & bit)) continue;        // axis not in this move
        if (gMove.axes_done & bit) continue;            // already confirmed done

        if (!motorsIsRunning(i)) {
            motorsBacklashCheck(i);
            gMove.axes_done |= bit;
        }
    }

    if (gMove.axes_done == gMove.axes_mask) {
        if (gMove.seek_mode) {
            // Reached maxSteps without touching — report error
            Serial.println(F("ERROR:SEEK:NOTOUCHED"));
        } else {
            Serial.print(F("DONE:"));
            Serial.print(gMove.done_label);
            if (gMove.include_pos) {
                Serial.print(':');
                Serial.print(motorsGetPos(gMove.pos_axis));
            }
            Serial.println();
        }
        gMove.active = false;
        // Only release if gAzDir (AZ) is also done — shared ENABLE pin kills all motors
        if (!gAzDir.active) {
            motorsRelease();
            ledSetState(LED_IDLE);
        }
    }
}

void motionStop() {
    motorsStopAll();
    gMove.active   = false;
    gAzDir.active  = false;
    gHomeAz.active = false;
    motorsRelease();   // worm gears self-lock — no need to hold current after stop
    ledSetState(LED_IDLE);
}

bool motionIsActive() {
    return gMove.active || gAzDir.active || gHomeAz.active;
}
