// PinTest — standalone check of the two AZ contact pads, before flashing the real firmware.
//
// Reads D11 (left pad) and D10 (right pad) with the internal pull-ups, the same way the
// AutoPolarAlign firmware does, and prints their state twice a second:
//   L:1  = the left pad is pulled to GND (a push rod is touching it, or it is shorted)
//   L:0  = open (pull-up holds the pin HIGH)
//
// Test: touch each pad with a wire to the Nano's GND, then bring each push rod onto its pad.
// Each must read 1 only while touching. A pad that reads 1 with nothing touching is shorted to
// the peg (check the Kapton); one that never reads 1 from its rod has no ground path back to
// the Nano: check the ground wire (hardware/README.md, Assembly step 3).
// The motors stay off: this sketch never drives the shield.

const uint8_t PIN_L = 11;   // AZ left contact  (config.h PIN_TOUCH_L)
const uint8_t PIN_R = 10;   // AZ right contact (config.h PIN_TOUCH_R)

void setup() {
    Serial.begin(115200);
    pinMode(PIN_L, INPUT_PULLUP);
    pinMode(PIN_R, INPUT_PULLUP);
    delay(50);
    Serial.println(F("PinTest ready: D11 = L, D10 = R, 1 = touching"));
}

void loop() {
    Serial.print(F("L:"));
    Serial.print(digitalRead(PIN_L) == LOW ? 1 : 0);
    Serial.print(F("  R:"));
    Serial.println(digitalRead(PIN_R) == LOW ? 1 : 0);
    delay(500);
}
