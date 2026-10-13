#include "touch.h"
#include "config.h"
#include "motors.h"
#include <Arduino.h>

// ── Debounce ──────────────────────────────────────────────────────────────────
// The contact pins bounce for a few milliseconds on make and break.
// We require the pin to read the same state for DEBOUNCE_MS consecutive
// milliseconds before accepting the transition and emitting an event.

static const uint8_t DEBOUNCE_MS = 10;

struct PinState {
    bool     confirmed;   // last confirmed (debounced) state: true = touching
    bool     candidate;   // state currently being debounced
    uint32_t sinceMs;     // millis() when candidate was last seen to change
};

static PinState sL = { false, false, 0 };
static PinState sR = { false, false, 0 };

static void debounce(PinState& ps, bool raw, const __FlashStringHelper* side) {
    if (raw != ps.candidate) {
        // New candidate — restart timer
        ps.candidate = raw;
        ps.sinceMs   = millis();
        return;
    }
    // Candidate is stable — check if held long enough
    if (raw != ps.confirmed && (millis() - ps.sinceMs) >= DEBOUNCE_MS) {
        ps.confirmed = raw;
        // Both screw positions at the moment of the event (1.2) — where in a stroke a contact
        // made or broke, which the timestamp alone cannot tell. "TOUCH L X:-123 Y:456"
        Serial.print(raw ? F("TOUCH ") : F("RELEASE "));
        Serial.print(side);
        Serial.print(F(" X:"));  Serial.print(motorsGetPos(AXIS_X));
        Serial.print(F(" Y:"));  Serial.println(motorsGetPos(AXIS_Y));
    }
}

void touchInit() {
    pinMode(PIN_TOUCH_L, INPUT_PULLUP);
    pinMode(PIN_TOUCH_R, INPUT_PULLUP);
    bool l = digitalRead(PIN_TOUCH_L) == LOW;
    bool r = digitalRead(PIN_TOUCH_R) == LOW;
    sL = { l, l, millis() };
    sR = { r, r, millis() };
}

bool touchIsLeft()  { return sL.confirmed; }
bool touchIsRight() { return sR.confirmed; }

bool touchIsPin(uint8_t pin) {
    return pin == PIN_TOUCH_L ? sL.confirmed : sR.confirmed;
}

void touchUpdate() {
    debounce(sL, digitalRead(PIN_TOUCH_L) == LOW, F("L"));
    debounce(sR, digitalRead(PIN_TOUCH_R) == LOW, F("R"));
}
