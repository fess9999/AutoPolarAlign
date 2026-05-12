#pragma once
#include <stdint.h>

enum LedState : uint8_t {
    LED_IDLE,
    LED_MOVING,
    LED_BACKLASH,
    LED_ACK,
    LED_ERROR,
    LED_BOOT,
    LED_OFF
};

void ledInit();
void ledSetState(LedState s);
void ledUpdate();
