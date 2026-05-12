#pragma once
#include <Arduino.h>

void serialUpdate();
void serialDispatch(char* buf, uint8_t len);
