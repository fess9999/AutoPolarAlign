#include "motion_tracker.h"
#include "config.h"
#include "motors.h"
#include "led_fsm.h"
#include <Arduino.h>
#include <string.h>

struct MoveSlot {
    bool    active;
    uint8_t axes_mask;
    uint8_t axes_done;
    char    done_label[12];
    bool    seek_mode;
    uint8_t seek_axis;
    uint8_t seek_pin;
};

static MoveSlot gMove = { false, 0, 0, "" };

void motionStart(uint8_t axes_mask, const char* done_label) {
    gMove.active     = true;
    gMove.axes_mask  = axes_mask;
    gMove.axes_done  = 0;
    gMove.seek_mode  = false;
    gMove.seek_axis  = 0;
    gMove.seek_pin   = 0;
    strncpy(gMove.done_label, done_label, sizeof(gMove.done_label) - 1);
    gMove.done_label[sizeof(gMove.done_label) - 1] = '\0';
}

void motionStartSeek(uint8_t axis, uint8_t touch_pin) {
    gMove.active        = true;
    gMove.axes_mask     = 1 << axis;
    gMove.axes_done     = 0;
    gMove.seek_mode     = true;
    gMove.seek_axis     = axis;
    gMove.seek_pin      = touch_pin;
    gMove.done_label[0] = '\0';
}

void motionUpdate() {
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
            motorsBacklashCheck(i); // corrects position counter if backlash was applied
            gMove.axes_done |= bit;
        }
    }

    if (gMove.axes_done == gMove.axes_mask) {
        if (gMove.seek_mode) {
            // Reached maxSteps without touching — report error
            Serial.println(F("ERROR:SEEK:NOTOUCHED"));
        } else {
            Serial.print(F("DONE:"));
            Serial.println(gMove.done_label);
        }
        gMove.active = false;
        motorsRelease();
        ledSetState(LED_IDLE);
    }
}

void motionStop() {
    motorsStopAll();
    gMove.active = false;
    ledSetState(LED_IDLE);
}

bool motionIsActive() {
    return gMove.active;
}
