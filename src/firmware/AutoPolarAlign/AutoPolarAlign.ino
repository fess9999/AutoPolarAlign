// AutoPolarAlign firmware
// Target: Arduino Nano (ATmega328P)
// Board:  CNC Shield V4 + 3x DRV8825
//
// Motor mapping:
//   X axis  ->  AZ left motor
//   Y axis  ->  AZ right motor
//   Z axis  ->  ALT motor

#include "config.h"
#include "eeprom_config.h"
#include "tmc_config.h"
#include "motors.h"
#include "motion_tracker.h"
#include "serial_parser.h"
#include "touch.h"
#include "led_fsm.h"

void setup() {
    Serial.begin(SERIAL_BAUD);
    configLoad();
    // tmcInit();  // DRV8825 — no UART needed
    motorsInit();
    touchInit();
    ledInit();
    Serial.println(F("APA:READY"));
}

void loop() {
    serialUpdate();
    motorsUpdate();
    motionUpdate();
    touchUpdate();
    ledUpdate();
}
