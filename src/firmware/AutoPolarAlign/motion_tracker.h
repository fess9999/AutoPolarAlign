#pragma once
#include <stdint.h>

void motionStart(uint8_t axes_mask, const char* done_label);
void motionStartSeek(uint8_t axis, uint8_t touch_pin);
void motionUpdate();
void motionStop();
bool motionIsActive();
