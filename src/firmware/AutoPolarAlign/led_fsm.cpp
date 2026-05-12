#include "led_fsm.h"
#include "config.h"
#include "eeprom_config.h"
#include <Arduino.h>

// ── Pattern table ─────────────────────────────────────────────────────────────
// Each pattern is a sequence of {on_ms, off_ms} pairs.
// repeat < 0  → loop forever
// repeat >= 0 → play this many times then revert to prevState

struct PatternStep { uint16_t on_ms; uint16_t off_ms; };

static const PatternStep PAT_BOOT[]     = { {50, 100} };  // × 3
static const PatternStep PAT_IDLE[]     = { {50, 950} };  // loop
static const PatternStep PAT_MOVING[]   = { {100, 100} }; // loop
static const PatternStep PAT_BACKLASH[] = { {300, 300} }; // loop
static const PatternStep PAT_ACK[]      = { {20, 0} };    // × 1
static const PatternStep PAT_ERROR[]    = { {50, 100}, {50, 500} }; // loop (double-blink)

struct PatternDef {
    const PatternStep* steps;
    uint8_t            stepCount;
    int8_t             repeat;   // -1 = loop, >=0 = finite
};

static const PatternDef PATTERNS[] = {
    /* LED_IDLE     */ { PAT_IDLE,     1, -1 },
    /* LED_MOVING   */ { PAT_MOVING,   1, -1 },
    /* LED_BACKLASH */ { PAT_BACKLASH, 1, -1 },
    /* LED_ACK      */ { PAT_ACK,      1,  1 },
    /* LED_ERROR    */ { PAT_ERROR,    2, -1 },
    /* LED_BOOT     */ { PAT_BOOT,     1,  3 },
    /* LED_OFF      */ { nullptr,      0, -1 },
};

// ── State ─────────────────────────────────────────────────────────────────────
static LedState  sState    = LED_BOOT;
static LedState  sPrev     = LED_IDLE;
static uint8_t   sStep     = 0;
static int8_t    sRepeat   = 0;
static bool      sPinHigh  = false;
static uint32_t  sNextMs   = 0;

static bool isOneShot(LedState s) {
    return s == LED_ACK || s == LED_BOOT;
}

void ledInit() {
    pinMode(PIN_LED, OUTPUT);
    digitalWrite(PIN_LED, LOW);
    ledSetState(LED_BOOT);
}

void ledSetState(LedState s) {
    if (isOneShot(s)) {
        sPrev = (sState == s) ? sPrev : sState; // don't overwrite prev with self
    }
    sState   = s;
    sStep    = 0;
    sPinHigh = false;
    sRepeat  = PATTERNS[s].repeat;
    sNextMs  = millis(); // fire immediately
}

void ledUpdate() {
    if (!gConfig.led_enabled || sState == LED_OFF) {
        digitalWrite(PIN_LED, LOW);
        return;
    }

    uint32_t now = millis();
    if (now < sNextMs) return;

    const PatternDef& pat = PATTERNS[sState];
    if (pat.steps == nullptr) return;

    if (!sPinHigh) {
        // Start ON phase
        digitalWrite(PIN_LED, HIGH);
        sPinHigh = true;
        sNextMs  = now + pat.steps[sStep].on_ms;
    } else {
        // Start OFF phase
        digitalWrite(PIN_LED, LOW);
        sPinHigh = false;
        sNextMs  = now + pat.steps[sStep].off_ms;

        // Advance step
        sStep = (sStep + 1) % pat.stepCount;

        // On full pattern cycle completion (step wraps to 0)
        if (sStep == 0) {
            if (sRepeat > 0) {
                sRepeat--;
                if (sRepeat == 0) {
                    // One-shot done — revert to previous state
                    LedState prev = sPrev;
                    sPrev  = LED_IDLE;
                    ledSetState(prev);
                    return;
                }
            }
        }
    }
}
