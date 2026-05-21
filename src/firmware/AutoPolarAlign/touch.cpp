#include "touch.h"
#include "config.h"
#include <Arduino.h>

static bool sLastL = false;
static bool sLastR = false;

void touchInit() {
    pinMode(PIN_TOUCH_L, INPUT_PULLUP);
    pinMode(PIN_TOUCH_R, INPUT_PULLUP);
    sLastL = digitalRead(PIN_TOUCH_L) == LOW;
    sLastR = digitalRead(PIN_TOUCH_R) == LOW;
}

bool touchIsLeft()  { return digitalRead(PIN_TOUCH_L) == LOW; }
bool touchIsRight() { return digitalRead(PIN_TOUCH_R) == LOW; }

void touchUpdate() {
    bool l = touchIsLeft();
    bool r = touchIsRight();
    if (l && !sLastL) Serial.println(F("TOUCH L"));
    if (r && !sLastR) Serial.println(F("TOUCH R"));
    sLastL = l;
    sLastR = r;
}
