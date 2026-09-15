#pragma once
#include <stdint.h>

void motorsInit();
void motorsUpdate();
void motorsEnable();
void motorsRelease();
void motorsApplyConfig(uint8_t axis);
void motorsResetPositions();     // Zero position counters (remembered directions are kept)
void motorsStopAll();         // Immediate halt — sets current position as target (all axes)
void motorsStopAxis(uint8_t axis); // Immediate halt for one axis only

// Last commanded direction per axis: +1, -1, or 0 = unknown. Backlash compensation is added
// when a move goes against it. Kept across STOP and RESET, and for PERSIST_DIR_MASK axes across
// reboots (EEPROM) — the Nano reboots on every serial connect.
int8_t motorsGetLastDir(uint8_t axis);
void   motorsSetLastDir(uint8_t axis, int8_t dir);

// Relative move with backlash compensation
void motorsMove(uint8_t axis, long steps);

// Called by motion tracker when distanceToGo() == 0
// Returns true if genuinely done (false if backlash injection is continuing)
bool motorsBacklashCheck(uint8_t axis);

long motorsGetPos(uint8_t axis);
bool motorsIsRunning(uint8_t axis);
