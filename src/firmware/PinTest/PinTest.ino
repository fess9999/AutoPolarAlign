// PinTest — standalone touch-pin diagnostic
// Reads A0..A3 with internal pull-ups and prints digital + analog values.
//
// Interpreting analog counts (rail ~4.5V over USB → ~920 counts = healthy HIGH):
//   ~900-1023  pull-up holding HIGH  → pin healthy, not touching
//   ~0-50      pin pulled to GND     → touching, OR shorted/damaged if nothing connected
//   in between marginal / noisy / partial short
//
// Digital column: 1 = LOW (touching), 0 = HIGH (idle), matching firmware convention.

const uint8_t PINS[] = { A0, A1, A2, A3 };
const char*   NAMES[] = { "A0", "A1", "A2", "A3" };
const uint8_t N = 4;

void setup() {
    Serial.begin(115200);
    for (uint8_t i = 0; i < N; i++) pinMode(PINS[i], INPUT_PULLUP);
    delay(50);
    Serial.println(F("PinTest ready — A0..A3 INPUT_PULLUP"));
}

void loop() {
     for (uint8_t i = 0; i < N; i++) pinMode(PINS[i], INPUT_PULLUP);
     
    for (uint8_t i = 0; i < N; i++) {
        int adc = analogRead(PINS[i]);          // 0..1023
        int dig = (digitalRead(PINS[i]) == LOW) ? 1 : 0;
        Serial.print(NAMES[i]);
        Serial.print(F(": adc="));
        Serial.print(adc);
        Serial.print(F(" dig="));
        Serial.print(dig);
        Serial.print(i < N - 1 ? F("  |  ") : F("\n"));
    }
    delay(1000);
}
