#pragma once
#include <stdint.h>

struct FirmwareConfig {
    uint16_t magic;
    uint16_t microstep_cfg;
    float    speed[3];            // steps/sec per axis
    float    accel[3];            // steps/sec² per axis
    int16_t  backlash[3];         // backlash steps per axis
    float    backlash_speed[3];   // steps/sec during backlash injection
    int8_t   az_map_x;            // +1 or -1
    int8_t   az_map_y;            // +1 or -1
    bool     led_enabled;
};

extern FirmwareConfig gConfig;

void configLoadDefaults();
void configLoad();
void configSave();
