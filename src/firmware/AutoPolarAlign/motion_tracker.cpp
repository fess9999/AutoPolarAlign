#include "motion_tracker.h"
#include "config.h"
#include "eeprom_config.h"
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
    bool       contactAtStart;    // true when contact pin was already LOW at command start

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
    gAzDir.contactAtStart     = (digitalRead(contactPin) == LOW);
    // When contactAtStart, force guardrailArmed=false so pre-command pin bounce cannot
    // prematurely fire the PUSH transition. guardrailArmed becomes true only after the
    // retract motor actually pulls away and guardrailPin goes HIGH for the first time.
    gAzDir.guardrailArmed     = !gAzDir.contactAtStart && (digitalRead(guardrailPin) == HIGH);
    gAzDir.pausedRemaining    = 0;
    gAzDir.dirLabel           = dirLabel;
    Serial.print(F("DBG:AZ:START:cas="));   Serial.print(gAzDir.contactAtStart);
    Serial.print(F(",arm="));               Serial.print(gAzDir.guardrailArmed);
    Serial.print(F(",cpin="));              Serial.print(digitalRead(contactPin));
    Serial.print(F(",gpin="));              Serial.println(digitalRead(guardrailPin));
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

        // Contact detection: only when not paused for guardrail.
        // When contactAtStart is true the push screw is already at the rod; delay the PUSH
        // transition until guardrailArmed (retract side has cleared) so the rod isn't jammed
        // between a retracting X and a pushing Y before X has backed off.
        if (!gAzDir.guardrailActive && contact &&
            (!gAzDir.contactAtStart || gAzDir.guardrailArmed)) {
            // Push motor has reached the rod — transition to PUSH phase.
            // Do NOT stop the motor; record position and redirect it to push
            // exactly logicalStepsTarget more steps from this contact point.
            gAzDir.pushStartPos    = motorsGetPos(gAzDir.pushAxis);
            gAzDir.phase           = AZ_DIR_PUSH;
            gAzDir.guardrailActive = false;
            gAzDir.guardrailArmed  = true; // always armed for push phase
            Serial.print(F("DBG:AZ:PUSH:startPos="));  Serial.println(gAzDir.pushStartPos);

            // Slow the push motor by 50 steps/sec so the retract screw outruns the rod
            // and clears contact naturally during the push stroke.
            motorsSetSpeed(gAzDir.pushAxis, gConfig.speed[gAzDir.pushAxis] - 50.0f);

            // Push motor: exactly logicalStepsTarget steps from contact point
            motorsMove(gAzDir.pushAxis,
                       (long)gAzDir.logicalStepsTarget * gAzDir.pushSign);

            // Retract motor: redirect to retract logicalStepsTarget more steps
            // (the approach move is cancelled; retract continues through push phase)
            motorsMove(gAzDir.retractAxis,
                       (long)gAzDir.logicalStepsTarget * gAzDir.retractSign);
            return;
        }

        // Approach timeout: push motor exhausted approach steps without transitioning to PUSH.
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

        // No guardrail in PUSH phase: the retract-side contact fires continuously
        // during normal operation because the rod moves in the push direction at the
        // same rate as the retract screw backs off. Pause-and-resume would stall forever.
        // Both motors run their assigned step counts simultaneously and finish together.

        // Completion: both motors stopped
        if (!motorsIsRunning(gAzDir.pushAxis)
            && !motorsIsRunning(gAzDir.retractAxis))
        {
            motorsApplyConfig(gAzDir.pushAxis); // restore push motor speed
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

    // On first contact: redirect motor to push HOME_AZ_SETTLE_STEPS more steps
    // into the rod instead of stopping dead at the threshold.  This ensures firm
    // contact and prevents the sensor from oscillating (TOUCH/RELEASE flutter)
    // after the motor releases.  Both axes use az_map_x as the extend direction
    // (same as HOME AZ approach — see handleHomeAz in serial_parser.cpp).
    if (!gHomeAz.xTouched && touchL) {
        motorsMove(AXIS_X, HOME_AZ_SETTLE_STEPS * (long)gConfig.az_map_x);
        gHomeAz.xTouched = true;
    }
    if (!gHomeAz.yTouched && touchR) {
        motorsMove(AXIS_Y, HOME_AZ_SETTLE_STEPS * (long)gConfig.az_map_x);
        gHomeAz.yTouched = true;
    }

    // Timeout: approach steps exhausted without contact (only while not yet touched).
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

    // Success: both axes contacted and settle moves complete.
    if (gHomeAz.xTouched && gHomeAz.yTouched
        && !motorsIsRunning(AXIS_X) && !motorsIsRunning(AXIS_Y)) {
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
