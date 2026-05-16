#include "tmc_config.h"
#include "config.h"
#include <Arduino.h>

#define TMC_BAUD         9600UL
#define TMC_BIT_US       (1000000UL / TMC_BAUD)  // ~104 µs per bit

#define TMC_REG_GCONF    0x00
#define TMC_REG_CHOPCONF 0x6C

// GCONF: I_scale_analog | en_spreadCycle | pdn_disable | mstep_reg_select | multistep_filt
#define TMC_GCONF_VAL    0x000001C5UL
// CHOPCONF: TOFF=3 HSTRT=5 HEND=0 TBL=2 MRES=8(full step) INTPOL=1
#define TMC_CHOPCONF_VAL 0x18010053UL

// ── CRC ──────────────────────────────────────────────────────────────────────

static uint8_t calcCRC(uint8_t *d, uint8_t len) {
    uint8_t crc = 0;
    for (uint8_t i = 0; i < len; i++) {
        uint8_t b = d[i];
        for (uint8_t j = 0; j < 8; j++) {
            if ((crc >> 7) ^ (b & 1)) crc = (crc << 1) ^ 0x07;
            else                       crc <<= 1;
            b >>= 1;
        }
    }
    return crc;
}

// ── TX (bit-bang) ─────────────────────────────────────────────────────────────

static void sendByte(uint8_t data) {
    noInterrupts();
    digitalWrite(PIN_TMC_TX, LOW);
    delayMicroseconds(TMC_BIT_US);
    for (uint8_t i = 0; i < 8; i++) {
        digitalWrite(PIN_TMC_TX, (data >> i) & 1);
        delayMicroseconds(TMC_BIT_US);
    }
    digitalWrite(PIN_TMC_TX, HIGH);
    delayMicroseconds(TMC_BIT_US);
    interrupts();
}

static void writeReg(uint8_t addr, uint32_t val) {
    uint8_t d[8];
    d[0] = 0x05;
    d[1] = 0x00;
    d[2] = addr | 0x80;
    d[3] = (val >> 24) & 0xFF;
    d[4] = (val >> 16) & 0xFF;
    d[5] = (val >>  8) & 0xFF;
    d[6] =  val        & 0xFF;
    d[7] = calcCRC(d, 7);

    Serial.print(F("REG 0x")); Serial.print(addr, HEX); Serial.print(F(":"));
    for (uint8_t i = 0; i < 8; i++) {
        Serial.print(' ');
        if (d[i] < 0x10) Serial.print('0');
        Serial.print(d[i], HEX);
    }
    Serial.println();

    for (uint8_t i = 0; i < 8; i++) sendByte(d[i]);
}

// ── RX (bit-bang) ─────────────────────────────────────────────────────────────

static uint8_t recvByte(uint32_t timeout_us) {
    uint32_t start = micros();
    while (digitalRead(PIN_TMC_RX) == HIGH) {
        if (micros() - start > timeout_us) return 0xFF;
    }
    delayMicroseconds(TMC_BIT_US + TMC_BIT_US / 2); // skip start bit, land mid bit-0
    uint8_t data = 0;
    for (uint8_t i = 0; i < 8; i++) {
        if (digitalRead(PIN_TMC_RX)) data |= (1 << i);
        if (i < 7) delayMicroseconds(TMC_BIT_US);
    }
    delayMicroseconds(TMC_BIT_US); // stop bit
    return data;
}

// Returns 0xFFFFFFFF on timeout or CRC error
static uint32_t readReg(uint8_t addr) {
    uint8_t req[4];
    req[0] = 0x05;
    req[1] = 0x00;
    req[2] = addr;          // no write flag
    req[3] = calcCRC(req, 3);
    for (uint8_t i = 0; i < 4; i++) sendByte(req[i]);

    // Tri-state TX so TMC2208 can drive the line for response
    pinMode(PIN_TMC_TX, INPUT);

    uint8_t resp[8];
    for (uint8_t i = 0; i < 8; i++)
        resp[i] = recvByte(10000UL); // 10 ms timeout per byte

    pinMode(PIN_TMC_TX, OUTPUT);
    digitalWrite(PIN_TMC_TX, HIGH);

    if (calcCRC(resp, 7) != resp[7]) return 0xFFFFFFFF;
    return ((uint32_t)resp[3] << 24) | ((uint32_t)resp[4] << 16)
         | ((uint32_t)resp[5] <<  8) |  resp[6];
}

// ── Public API ────────────────────────────────────────────────────────────────

void tmcInit() {
    pinMode(PIN_TMC_TX, OUTPUT);
    digitalWrite(PIN_TMC_TX, HIGH);
    delay(200);

    for (uint8_t n = 0; n < 5; n++) {
        writeReg(TMC_REG_GCONF,    TMC_GCONF_VAL);    delay(100);
        writeReg(TMC_REG_CHOPCONF, TMC_CHOPCONF_VAL); delay(100);
    }
}

void tmcPrintStatus() {
    // D10 must be wired to UART line for reads
    pinMode(PIN_TMC_RX, INPUT_PULLUP);

    auto printReg = [](const __FlashStringHelper *label, uint8_t addr) {
        uint32_t val = readReg(addr);
        Serial.print(label);
        if (val == 0xFFFFFFFF) Serial.println(F("ERR"));
        else { Serial.print(F("0x")); Serial.println(val, HEX); }
    };

    printReg(F("GCONF:    "), TMC_REG_GCONF);
    printReg(F("CHOPCONF: "), TMC_REG_CHOPCONF);
}

void tmcApply() {
    tmcInit();
    Serial.println(F("TMC:APPLIED"));
    tmcPrintStatus();
}

void tmcLoopbackTest() {
    pinMode(PIN_TMC_RX, INPUT_PULLUP);
    pinMode(PIN_TMC_TX, OUTPUT);
    digitalWrite(PIN_TMC_TX, LOW);
    delay(1);
    bool connected = (digitalRead(PIN_TMC_RX) == LOW);
    digitalWrite(PIN_TMC_TX, HIGH);
    Serial.println(connected ? F("D9-D10:CONNECTED") : F("D9-D10:OPEN"));
}
