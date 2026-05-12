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
};

static MoveSlot gMove = { false, 0, 0, "" };

void motionStart(uint8_t axes_mask, const char* done_label) {
    gMove.active    = true;
    gMove.axes_mask = axes_mask;
    gMove.axes_done = 0;
    strncpy(gMove.done_label, done_label, sizeof(gMove.done_label) - 1);
    gMove.done_label[sizeof(gMove.done_label) - 1] = '\0';
}

void motionUpdate() {
    if (!gMove.active) return;

    for (uint8_t i = 0; i < AXIS_COUNT; i++) {
        uint8_t bit = 1 << i;
        if (!(gMove.axes_mask & bit)) continue;        // axis not in this move
        if (gMove.axes_done & bit) continue;            // already confirmed done

        if (!motorsIsRunning(i)) {
            if (motorsBacklashCheck(i)) {
                // Genuinely done
                gMove.axes_done |= bit;
            }
            // else backlash injection just started — will be picked up next loop
        }
    }

    if (gMove.axes_done == gMove.axes_mask) {
        Serial.print(F("DONE:"));
        Serial.println(gMove.done_label);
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
