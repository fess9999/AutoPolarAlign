#include "eeprom_config.h"
#include "config.h"
#include <Arduino.h>
#include <EEPROM.h>

FirmwareConfig gConfig;
int16_t        gHomePreload = DEFAULT_HOME_PRELOAD;

void configLoadDefaults() {
    gConfig.magic               = EEPROM_MAGIC;
    gConfig.microstep_cfg       = DEFAULT_MICROSTEP_CFG;
    gConfig.az_map_x            = DEFAULT_AZ_MAP_X;
    gConfig.az_map_y            = DEFAULT_AZ_MAP_Y;
    gConfig.led_enabled         = DEFAULT_LED_ENABLED;
    gConfig.max_approach_steps  = DEFAULT_MAX_APPROACH_STEPS;
    gConfig.alt_up_sign         = DEFAULT_ALT_UP_SIGN;
    for (int i = 0; i < AXIS_COUNT; i++) {
        gConfig.speed[i]    = DEFAULT_SPEED;
        gConfig.accel[i]    = DEFAULT_ACCEL;
        gConfig.backlash[i] = DEFAULT_BACKLASH;
    }
}

void configLoad() {
    EEPROM.get(EEPROM_BASE_ADDR, gConfig);
    if (gConfig.magic != EEPROM_MAGIC) {
        Serial.println(F("WARN:EEPROM_RESET"));
        configLoadDefaults();
        configSave();
    }
    preloadLoad();
}

void configSave() {
    EEPROM.put(EEPROM_BASE_ADDR, gConfig);
}

void preloadLoad() {
    int16_t v;
    EEPROM.get(EEPROM_PRELOAD_ADDR + 1, v);
    if (EEPROM.read(EEPROM_PRELOAD_ADDR) == EEPROM_PRELOAD_MAGIC && v >= 0 && v <= HOME_PRELOAD_MAX)
        gHomePreload = v;
    else
        gHomePreload = DEFAULT_HOME_PRELOAD;
}

void preloadSave() {
    EEPROM.update(EEPROM_PRELOAD_ADDR, EEPROM_PRELOAD_MAGIC);
    EEPROM.put(EEPROM_PRELOAD_ADDR + 1, gHomePreload);
}
