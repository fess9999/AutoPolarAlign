#pragma once
#include <stdint.h>

void touchInit();
// Call every loop — emits debounced "TOUCH L/R" on make, "RELEASE L/R" on break.
void touchUpdate();
bool touchIsLeft();   // returns debounced confirmed state
bool touchIsRight();

// Debounced state for either PIN_TOUCH_L or PIN_TOUCH_R, looked up by pin number —
// for callers that hold a pin variable rather than knowing L/R at compile time.
bool touchIsPin(uint8_t pin);
