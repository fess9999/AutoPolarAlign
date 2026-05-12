#pragma once
#include <stdint.h>

void motionStart(uint8_t axes_mask, const char* done_label);
void motionUpdate();
void motionStop();
bool motionIsActive();
