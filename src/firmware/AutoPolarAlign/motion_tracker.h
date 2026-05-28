#pragma once
#include <stdint.h>

// ── Standard motion (gMove) ───────────────────────────────────────────────────
void motionStart(uint8_t axes_mask, const char* done_label);
void motionStartWithPos(uint8_t axes_mask, const char* done_label, uint8_t pos_axis);
void motionStartSeek(uint8_t axis, uint8_t touch_pin);

// ── Directed AZ move (gAzDir) — MOVE AZ L/R ──────────────────────────────────
// Both motors start simultaneously; firmware handles approach-to-contact,
// guardrail protection, and push phase. Emits DONE:AZ:L/R:<az_pos>.
void motionStartAzDir(uint8_t pushAxis,    uint8_t retractAxis,
                      uint8_t contactPin,  uint8_t guardrailPin,
                      int8_t  pushSign,    int8_t  retractSign,
                      long    logicalSteps, char    dirLabel,
                      long    approachTarget);

// ── AZ home (gHomeAz) — HOME AZ ──────────────────────────────────────────────
// Drives both X and Y toward rod contact simultaneously.
// Each axis stops the moment its touch pin fires.
// xTouched / yTouched: pass true if the axis is already in contact at start.
// Emits DONE:HOME:AZ:X:<x_pos>:Y:<y_pos> or ERROR:HOME:AZ:NOTOUCHED.
void motionStartHomeAz(bool xTouched, bool yTouched);

void motionUpdate();
void motionStop();
bool motionIsActive();

// ── Logical axis positions ────────────────────────────────────────────────────
// AZ: accumulated push steps only (approach and retract excluded). L = −, R = +.
// ALT: use motorsGetPos(AXIS_Z) — backlash correction already zeroes overshoot.
long motionGetLogicalAzPos();
void motionResetLogicalPositions();
