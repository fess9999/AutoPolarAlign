#pragma once
#include <stdint.h>

void touchInit();
// Call every loop — emits debounced "TOUCH L/R" on make, "RELEASE L/R" on break.
void touchUpdate();
bool touchIsLeft();   // returns debounced confirmed state
bool touchIsRight();
