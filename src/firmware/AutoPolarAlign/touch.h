#pragma once
#include <stdint.h>

void touchInit();
void touchUpdate();   // call every loop — emits "TOUCH L" / "TOUCH R" on rising contact edge
bool touchIsLeft();
bool touchIsRight();
