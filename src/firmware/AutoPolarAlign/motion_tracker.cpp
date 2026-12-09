#include "motion_tracker.h"
#include "config.h"
#include "eeprom_config.h"
#include "motors.h"
#include "led_fsm.h"
#include "touch.h"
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

    uint8_t    pushAxis;          // motor that extends/pushes the peg
    uint8_t    retractAxis;       // motor that retracts throughout
    uint8_t    contactPin;        // touch pin that signals push-motor contact
    uint8_t    retractPin;        // touch pin on the retract side

    int8_t     pushSign;          // +1 or -1 — push direction
    int8_t     retractSign;       // +1 or -1 — retract direction

    long       logicalStepsTarget; // steps to push after contact
    long       pushStartPos;       // push-axis position at moment of contact
    long       pushCmdPos;         // push-axis position when the command arrived (1.2)
    long       retractCmdPos;      // retract-axis position when the command arrived (1.2)
    bool       contactReported;    // DBG:AZ:CONTACT already sent for this move

    bool       retractReady;      // true once retract axis has cleared contact (or never touched)
    bool       pushWaiting;       // true while push axis is paused at contact, waiting on retract

    char       dirLabel;          // 'L' or 'R' for DONE response
};

static AzDirectedMove gAzDir = { false };

// ── AZ home slot (gHomeAz) — HOME AZ ─────────────────────────────────────────

struct HomeAzMove {
    bool active;
    bool xTouched;    // X axis has made contact
    bool yTouched;    // Y axis has made contact
    bool approached;  // at least one screw started off the peg (else no preload: see below)
    bool preloading;  // both touched; both screws are running the preload
};

static HomeAzMove gHomeAz = { false };

void motionStartHomeAz(bool xTouched, bool yTouched) {
    gHomeAz.active     = true;
    gHomeAz.xTouched   = xTouched;
    gHomeAz.yTouched   = yTouched;
    gHomeAz.approached = !(xTouched && yTouched);
    gHomeAz.preloading = false;
}

void motionStartAzDir(uint8_t pushAxis,    uint8_t retractAxis,
                      uint8_t contactPin,  uint8_t retractPin,
                      int8_t  pushSign,    int8_t  retractSign,
                      long    logicalSteps, char    dirLabel,
                      long    maxApproachSteps)
{
    gAzDir.active             = true;
    gAzDir.phase              = AZ_DIR_APPROACH;
    gAzDir.pushAxis           = pushAxis;
    gAzDir.retractAxis        = retractAxis;
    gAzDir.contactPin         = contactPin;
    gAzDir.retractPin         = retractPin;
    gAzDir.pushSign           = pushSign;
    gAzDir.retractSign        = retractSign;
    gAzDir.logicalStepsTarget = logicalSteps;
    gAzDir.pushStartPos       = 0;
    gAzDir.pushWaiting        = false;
    gAzDir.dirLabel           = dirLabel;
    gAzDir.pushCmdPos         = motorsGetPos(pushAxis);
    gAzDir.retractCmdPos      = motorsGetPos(retractAxis);
    gAzDir.contactReported    = false;

    // Debounced reads (touchIsPin) — the contact sensors bounce for a few ms
    // right at the transition point, which is exactly where this state machine
    // makes irreversible decisions (stop the retract motor, transition to PUSH).
    // A raw digitalRead here could act on a transient bounce instead of genuine
    // contact/clearance.
    bool retractTouching = touchIsPin(retractPin);
    gAzDir.retractReady  = !retractTouching;

    // Push always drives toward contact.
    motorsMove(pushAxis, maxApproachSteps * (long)pushSign);

    // Retract only needs to move if it starts out touching the peg — otherwise
    // it stays put (self-locked) until the PUSH phase redirects it.
    if (retractTouching)
        motorsMove(retractAxis, maxApproachSteps * (long)retractSign);

    Serial.print(F("DBG:AZ:START:pushTouch="));
    Serial.print(touchIsPin(contactPin));
    Serial.print(F(",retractTouch="));
    Serial.print(retractTouching);
    Serial.print(F(",X="));  Serial.print(motorsGetPos(AXIS_X));
    Serial.print(F(",Y="));  Serial.println(motorsGetPos(AXIS_Y));
}

// Steps an axis has travelled since the command arrived — approach and clearing are not part of
// the logical AZ count, so without these (1.2) the logs could only guess them from timing.
static long azDirTravel(uint8_t axis, long cmdPos) {
    long d = motorsGetPos(axis) - cmdPos;
    return d < 0 ? -d : d;
}

static void azDirReportContact() {
    if (gAzDir.contactReported) return;
    gAzDir.contactReported = true;
    Serial.print(F("DBG:AZ:CONTACT:steps="));
    Serial.println(azDirTravel(gAzDir.pushAxis, gAzDir.pushCmdPos));
}

// ── AzDir state machine ───────────────────────────────────────────────────────

// Aborts the AZ directed move with an error. If a concurrent ALT move is
// running, kill it too — we won't send its DONE so the plugin must not wait
// for it (it throws on the AZ error). Otherwise stop whichever axis is still
// running (the other one is already stopped, since that's what triggered the abort).
static void azDirAbort(const __FlashStringHelper* msg, uint8_t axisToStop) {
    Serial.println(msg);
    if (gMove.active) {
        motorsStopAll();
        gMove.active = false;   // suppress orphaned DONE:ALT
    } else {
        motorsStopAxis(axisToStop);
    }
    gAzDir.active = false;
    motorsRelease();
    ledSetState(LED_IDLE);
}

// Both motors get a fresh relative target of exactly logicalStepsTarget steps,
// same direction as during APPROACH (pushSign/retractSign unchanged) — this
// replaces whatever distance was left of the APPROACH-phase move with a
// precise count measured from the contact point, not a direction change.
// Both run at normal configured speed. Retract clearance was already
// established during APPROACH (or wasn't needed); equal speeds hold that
// clearance constant for the rest of the push.
// Called either as a smooth continuation (push never stopped — retract was
// already clear when push touched) or as a resume after push paused waiting
// on retract.
static void azDirTransitionToPush() {
    gAzDir.pushStartPos = motorsGetPos(gAzDir.pushAxis);
    gAzDir.phase        = AZ_DIR_PUSH;
    Serial.print(F("DBG:AZ:PUSH:startPos="));  Serial.println(gAzDir.pushStartPos);

    motorsMove(gAzDir.pushAxis,
               (long)gAzDir.logicalStepsTarget * gAzDir.pushSign);
    motorsMove(gAzDir.retractAxis,
               (long)gAzDir.logicalStepsTarget * gAzDir.retractSign);
}

static void motionUpdateAzDir() {
    if (!gAzDir.active) return;

    // Debounced reads — see note in motionStartAzDir.
    bool contact      = touchIsPin(gAzDir.contactPin);
    bool retractTouch = touchIsPin(gAzDir.retractPin);

    // ── APPROACH phase ────────────────────────────────────────────────────────
    if (gAzDir.phase == AZ_DIR_APPROACH) {

        // Retract clearing completion: stop it the instant it releases contact —
        // PUSH phase will give it a fresh, precise target regardless of where it ends up.
        if (!gAzDir.retractReady && !retractTouch) {
            gAzDir.retractReady = true;
            motorsStopAxis(gAzDir.retractAxis);
            Serial.print(F("DBG:AZ:CLEAR:steps="));
            Serial.println(azDirTravel(gAzDir.retractAxis, gAzDir.retractCmdPos));

            // Push was already touching and paused waiting on this — go now.
            if (gAzDir.pushWaiting) {
                azDirTransitionToPush();
                return;
            }
        }

        // Retract stuck: ran out of approach travel while still touching.
        if (!gAzDir.retractReady && !motorsIsRunning(gAzDir.retractAxis)) {
            azDirAbort(F("ERROR:AZ:RETRACT_STUCK"), gAzDir.pushAxis);
            return;
        }

        // Push contact.
        if (!gAzDir.pushWaiting && contact) {
            azDirReportContact();
            if (gAzDir.retractReady) {
                // Retract already clear — continue smoothly into PUSH, no stop.
                azDirTransitionToPush();
                return;
            }
            // Retract not ready yet — pause push and hold rather than
            // drilling further into the peg while it clears.
            motorsStopAxis(gAzDir.pushAxis);
            gAzDir.pushWaiting = true;
        }

        // Push approach timeout: exhausted approach steps without ever touching.
        if (!gAzDir.pushWaiting && !motorsIsRunning(gAzDir.pushAxis)) {
            azDirAbort(F("ERROR:AZ:NOTOUCHED"), gAzDir.retractAxis);
            return;
        }
        return;
    }

    // ── PUSH phase ────────────────────────────────────────────────────────────
    if (gAzDir.phase == AZ_DIR_PUSH) {

        // Both motors run their assigned step counts simultaneously and finish together.

        // Completion: both motors stopped
        if (!motorsIsRunning(gAzDir.pushAxis)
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

            Serial.print(F("DBG:AZ:END:X="));  Serial.print(motorsGetPos(AXIS_X));
            Serial.print(F(",Y="));            Serial.println(motorsGetPos(AXIS_Y));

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

static void motionHomeAzDone() {
    Serial.print(F("DONE:HOME:AZ:X:"));
    Serial.print(motorsGetPos(AXIS_X));
    Serial.print(F(":Y:"));
    Serial.println(motorsGetPos(AXIS_Y));
    gHomeAz.active = false;
    motorsRelease();          // worm gears self-lock: the preload stays in after release
    ledSetState(LED_IDLE);
}

static void motionUpdateHomeAz() {
    if (!gHomeAz.active) return;

    // ── Preload phase: both screws were driven gHomePreload steps into the peg together ──
    if (gHomeAz.preloading) {
        if (!motorsIsRunning(AXIS_X) && !motorsIsRunning(AXIS_Y)) motionHomeAzDone();
        return;
    }

    // Debounced reads, as in MOVE AZ: a contact bounce must not stop a screw short of the peg.
    bool touchL = touchIsLeft();
    bool touchR = touchIsRight();

    // Stop each screw dead at contact (setCurrentPosition, no deceleration run-on). It then waits,
    // self-locked, for the other: a screw that pushed on alone would turn the mount.
    if (!gHomeAz.xTouched && touchL) {
        motorsStopAxis(AXIS_X);
        gHomeAz.xTouched = true;
    }
    if (!gHomeAz.yTouched && touchR) {
        motorsStopAxis(AXIS_Y);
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

    if (!gHomeAz.xTouched || !gHomeAz.yTouched) return;

    // Both on the peg. Preload only if this HOME brought a screw in: with both already touching at
    // start the peg is most likely clamped by an earlier HOME, and a second preload would stack.
    if (gHomeAz.approached && gHomePreload > 0) {
        Serial.print(F("DBG:HOME:AZ:PRELOAD:steps=")); Serial.print(gHomePreload);
        Serial.print(F(",X="));                        Serial.print(motorsGetPos(AXIS_X));
        Serial.print(F(",Y="));                        Serial.println(motorsGetPos(AXIS_Y));
        // Both extend in the az_map_x direction, same as the approach (see handleHomeAz).
        motorsMove(AXIS_X, (long)gHomePreload * gConfig.az_map_x);
        motorsMove(AXIS_Y, (long)gHomePreload * gConfig.az_map_x);
        gHomeAz.preloading = true;
        return;
    }
    motionHomeAzDone();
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
