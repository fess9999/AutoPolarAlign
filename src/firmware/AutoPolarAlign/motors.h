#pragma once
#include <stdint.h>

void motorsInit();
void motorsUpdate();
void motorsEnable();
void motorsRelease();
void motorsApplyConfig(uint8_t axis);
void motorsResetPositions();
void motorsStopAll();         // Immediate halt — sets current position as target (all axes)
void motorsStopAxis(uint8_t axis); // Immediate halt for one axis only

// Relative move with backlash compensation
void motorsMove(uint8_t axis, long steps);

// Called by motion tracker when distanceToGo() == 0
// Returns true if genuinely done (false if backlash injection is continuing)
bool motorsBacklashCheck(uint8_t axis);

long motorsGetPos(uint8_t axis);
bool motorsIsRunning(uint8_t axis);
void motorsSetSpeed(uint8_t axis, float speed);
