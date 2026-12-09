#pragma once
#include <stdint.h>

struct FirmwareConfig {
    uint16_t magic;
    uint16_t microstep_cfg;
    float    speed[3];            // steps/sec per axis
    float    accel[3];            // steps/sec² per axis
    int16_t  backlash[3];         // backlash steps per axis
    int8_t   az_map_x;            // +1 or -1
    int8_t   az_map_y;            // +1 or -1
    bool     led_enabled;
    int32_t  max_approach_steps;  // MOVE AZ L/R approach limit before NOTOUCHED error
    int8_t   alt_up_sign;         // +1 or -1: which Z direction raises altitude
};

extern FirmwareConfig gConfig;

void configLoadDefaults();
void configLoad();
void configSave();

// HOME AZ preload steps (1.3) — stored outside FirmwareConfig, see config.h.
extern int16_t gHomePreload;
void preloadLoad();
void preloadSave();
