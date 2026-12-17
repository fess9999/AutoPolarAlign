#include "serial_parser.h"
#include "config.h"
#include "eeprom_config.h"
#include "motors.h"
#include "motion_tracker.h"
#include "led_fsm.h"
#include "tmc_config.h"
#include "touch.h"
#include <Arduino.h>
#include <stdlib.h>
#include <string.h>

static char   sBuf[SERIAL_BUF_SIZE];
static uint8_t sBufLen = 0;

// ── Tokeniser ─────────────────────────────────────────────────────────────────
#define MAX_TOKENS 8
static char*  tokens[MAX_TOKENS];
static uint8_t tokenCount;

static void tokenise(char* buf) {
    tokenCount = 0;
    char* p = buf;
    while (*p && tokenCount < MAX_TOKENS) {
        while (*p == ' ') p++;
        if (!*p) break;
        tokens[tokenCount++] = p;
        while (*p && *p != ' ') p++;
        if (*p) *p++ = '\0';
    }
}

static bool tokenIs(uint8_t idx, const char* s) {
    return idx < tokenCount && strcasecmp(tokens[idx], s) == 0;
}

static long tokenLong(uint8_t idx, long def = 0) {
    if (idx >= tokenCount) return def;
    return atol(tokens[idx]);
}

static float tokenFloat(uint8_t idx, float def = 0.0f) {
    if (idx >= tokenCount) return def;
    return (float)atof(tokens[idx]);
}

// ── Response helpers ──────────────────────────────────────────────────────────
static void replyOK()               { Serial.println(F("OK")); }
static void replyErr(const __FlashStringHelper* msg) {
    Serial.print(F("ERROR:"));
    Serial.println(msg);
    ledSetState(LED_ERROR);
}
static void replyACK() {
    Serial.println(F("ACK"));
    ledSetState(LED_ACK);
}

// ── Axis name helper ──────────────────────────────────────────────────────────
static int8_t parseAxis(uint8_t idx) {
    if (idx >= tokenCount) return -1;
    if (tokenIs(idx, "X"))   return AXIS_X;
    if (tokenIs(idx, "Y"))   return AXIS_Y;
    if (tokenIs(idx, "Z"))   return AXIS_Z;
    return -1;
}

// ── Command handlers ──────────────────────────────────────────────────────────

static void handleIdentify() {
    Serial.println(F(FW_NAME ":" FW_VERSION));
}

static void handleStatus() {
    Serial.print(motionIsActive() ? F("MOVING") : F("IDLE"));
    Serial.print(F("|X:")); Serial.print(motorsGetPos(AXIS_X));
    Serial.print(F("|Y:")); Serial.print(motorsGetPos(AXIS_Y));
    Serial.print(F("|Z:")); Serial.print(motorsGetPos(AXIS_Z));
    Serial.print(F("|AZ:"));  Serial.print(motionGetLogicalAzPos());
    // ALT: multiply by alt_up_sign so UP always yields a positive logical delta,
    // matching the simulator convention: _altError -= dAlt/coeff.
    Serial.print(F("|ALT:")); Serial.println((long)gConfig.alt_up_sign * motorsGetPos(AXIS_Z));
}

static void handleGetPos() {
    // GET POS [X|Y|Z|AZ|ALT]
    if (tokenCount >= 3) {
        if      (tokenIs(2, "X"))   { Serial.print(F("X:"));   Serial.println(motorsGetPos(AXIS_X)); }
        else if (tokenIs(2, "Y"))   { Serial.print(F("Y:"));   Serial.println(motorsGetPos(AXIS_Y)); }
        else if (tokenIs(2, "Z"))   { Serial.print(F("Z:"));   Serial.println(motorsGetPos(AXIS_Z)); }
        else if (tokenIs(2, "AZ"))  { Serial.print(F("AZ:"));  Serial.println(motionGetLogicalAzPos()); }
        else if (tokenIs(2, "ALT")) { Serial.print(F("ALT:")); Serial.println((long)gConfig.alt_up_sign * motorsGetPos(AXIS_Z)); }
        else replyErr(F("ARGS"));
    } else {
        Serial.print(F("X:"));   Serial.print(motorsGetPos(AXIS_X));
        Serial.print(F("|Y:")); Serial.print(motorsGetPos(AXIS_Y));
        Serial.print(F("|Z:")); Serial.print(motorsGetPos(AXIS_Z));
        Serial.print(F("|AZ:"));  Serial.print(motionGetLogicalAzPos());
        Serial.print(F("|ALT:")); Serial.println((long)gConfig.alt_up_sign * motorsGetPos(AXIS_Z));
    }
}

static void handleStop() {
    motionStop();
    replyOK();
    ledSetState(LED_IDLE);
}

static void handleReset() {
    motorsResetPositions();
    motionResetLogicalPositions();
    replyOK();
}

static void handleRelease() {
    motorsRelease();
    replyOK();
}

static void handleGetConfig() {
    Serial.print(F("MICROSTEP_CFG:")); Serial.print(gConfig.microstep_cfg);
    Serial.print(F("|SPEED_X:"));      Serial.print(gConfig.speed[AXIS_X]);
    Serial.print(F("|SPEED_Y:"));      Serial.print(gConfig.speed[AXIS_Y]);
    Serial.print(F("|SPEED_Z:"));      Serial.print(gConfig.speed[AXIS_Z]);
    Serial.print(F("|ACCEL_X:"));      Serial.print(gConfig.accel[AXIS_X]);
    Serial.print(F("|ACCEL_Y:"));      Serial.print(gConfig.accel[AXIS_Y]);
    Serial.print(F("|ACCEL_Z:"));      Serial.print(gConfig.accel[AXIS_Z]);
    Serial.print(F("|AZ_MAP:"));
        Serial.print(gConfig.az_map_x > 0 ? "+1" : "-1");
        Serial.print(',');
        Serial.print(gConfig.az_map_y > 0 ? "+1" : "-1");
    Serial.print(F("|BACKLASH_X:"));    Serial.print(gConfig.backlash[AXIS_X]);
    Serial.print(F("|BACKLASH_Y:"));    Serial.print(gConfig.backlash[AXIS_Y]);
    Serial.print(F("|BACKLASH_Z:"));    Serial.print(gConfig.backlash[AXIS_Z]);
    Serial.print(F("|LED:"));           Serial.print(gConfig.led_enabled ? F("ON") : F("OFF"));
    Serial.print(F("|MAX_APPROACH:"));  Serial.print(gConfig.max_approach_steps);
    Serial.print(F("|ALT_UP_SIGN:"));   Serial.print(gConfig.alt_up_sign > 0 ? F("+1") : F("-1"));
    Serial.print(F("|HOME_PRELOAD:"));  Serial.println(gHomePreload);
}

static void handleGetBacklash() {
    // X:<n>|Y:<n>|Z:<n>|ZDIR:+1|-1|0|ALTDIR:UP|DOWN|NONE
    // ZDIR is the raw Z direction compensation is judged against (remembered in EEPROM); ALTDIR is
    // the same in MOVE ALT terms via alt_up_sign, so a client needs no sign convention.
    Serial.print(F("X:")); Serial.print(gConfig.backlash[AXIS_X]);
    Serial.print(F("|Y:")); Serial.print(gConfig.backlash[AXIS_Y]);
    Serial.print(F("|Z:")); Serial.print(gConfig.backlash[AXIS_Z]);
    int8_t zdir = motorsGetLastDir(AXIS_Z);
    Serial.print(F("|ZDIR:"));   Serial.print(zdir > 0 ? F("+1") : zdir < 0 ? F("-1") : F("0"));
    Serial.print(F("|ALTDIR:"));
    Serial.println(zdir == 0 ? F("NONE") : zdir == gConfig.alt_up_sign ? F("UP") : F("DOWN"));
}

static void handleSetLastDir() {
    // SET LASTDIR X/Y/Z +1|-1|0 — override the remembered direction, e.g. after the screws were
    // turned by hand. 0 = unknown: the next move on that axis gets no backlash compensation.
    int8_t ax = parseAxis(2);
    if (ax < 0 || tokenCount < 4) { replyErr(F("ARGS")); return; }
    int8_t d;
    if      (tokenIs(3, "+1") || tokenIs(3, "1")) d = 1;
    else if (tokenIs(3, "-1"))                    d = -1;
    else if (tokenIs(3, "0"))                     d = 0;
    else { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }
    motorsSetLastDir(ax, d);
    replyOK();
}

// ── SET handlers ──────────────────────────────────────────────────────────────

static void handleSetSpeed() {
    // SET SPEED X/Y/Z <val>
    int8_t ax = parseAxis(2);
    if (ax < 0 || tokenCount < 4) { replyErr(F("ARGS")); return; }
    gConfig.speed[ax] = tokenFloat(3);
    motorsApplyConfig(ax);
    configSave();
    replyOK();
}

static void handleSetAccel() {
    int8_t ax = parseAxis(2);
    if (ax < 0 || tokenCount < 4) { replyErr(F("ARGS")); return; }
    gConfig.accel[ax] = tokenFloat(3);
    motorsApplyConfig(ax);
    configSave();
    replyOK();
}

static void handleSetMicrostep() {
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    gConfig.microstep_cfg = (uint16_t)tokenLong(2);
    configSave();
    replyOK();
}

static void handleSetAzMap() {
    // SET AZ_MAP <x> <y>: x = the JOG sign that drives X towards the peg; y = Y's sign in MOVE AZ, which is
    // its RETRACT direction, so it must be -x (SEEK and HOME AZ extend both screws with x). A same-sign pair
    // would drive both screws into the peg at once in MOVE AZ: refused.
    if (tokenCount < 4) { replyErr(F("ARGS")); return; }
    long mx = tokenLong(2), my = tokenLong(3);
    if ((mx != 1 && mx != -1) || my != -mx) { replyErr(F("ARGS")); return; }
    gConfig.az_map_x = (int8_t)mx;
    gConfig.az_map_y = (int8_t)my;
    configSave();
    replyOK();
}

static void handleSetBacklash() {
    // SET BACKLASH X/Y/Z <steps>
    int8_t ax = parseAxis(2);
    if (ax < 0 || tokenCount < 4) { replyErr(F("ARGS")); return; }
    gConfig.backlash[ax] = (int16_t)tokenLong(3);
    configSave();
    replyOK();
}


static void handleSetLed() {
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    gConfig.led_enabled = tokenIs(2, "ON");
    configSave();
    replyOK();
}

static void handleSetMaxApproach() {
    // SET MAX_APPROACH <steps>
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    gConfig.max_approach_steps = tokenLong(2);
    configSave();
    replyOK();
}

static void handleSetHomePreload() {
    // SET HOME_PRELOAD <steps>   0 = off (stop at contact), at most HOME_PRELOAD_MAX
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    long v = tokenLong(2);
    if (v < 0 || v > HOME_PRELOAD_MAX) { replyErr(F("ARGS")); return; }
    gHomePreload = (int16_t)v;
    preloadSave();
    replyOK();
}

static void handleSetAltUpSign() {
    // SET ALT_UP_SIGN +1|-1
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    int8_t s = (int8_t)tokenLong(2);
    if (s != 1 && s != -1) { replyErr(F("ARGS")); return; }
    gConfig.alt_up_sign = s;
    configSave();
    replyOK();
}

// ── Diagnostic: manual step pulse, bypasses AccelStepper ─────────────────────
static void handleTest() {
    // TEST X|Y|Z <steps> — one step per second, blocking
    int8_t ax = parseAxis(1);
    if (ax < 0 || tokenCount < 3) { replyErr(F("ARGS")); return; }

    const uint8_t stepPins[3] = { PIN_X_STEP, PIN_Y_STEP, PIN_Z_STEP };
    const uint8_t dirPins[3]  = { PIN_X_DIR,  PIN_Y_DIR,  PIN_Z_DIR  };

    long steps = tokenLong(2);
    uint8_t sPin = stepPins[ax];
    uint8_t dPin = dirPins[ax];

    digitalWrite(dPin, steps > 0 ? HIGH : LOW);
    if (steps < 0) steps = -steps;

    motorsEnable();
    for (long i = 0; i < steps; i++) {
        digitalWrite(PIN_LED, HIGH);
        digitalWrite(sPin, HIGH);
        delay(500);
        digitalWrite(PIN_LED, LOW);
        digitalWrite(sPin, LOW);
        delay(500);
    }
    Serial.println(F("OK"));
}

// ── Touch / Seek handlers ─────────────────────────────────────────────────────

static void handleGetTouch() {
    Serial.print(F("L:"));
    Serial.print(digitalRead(PIN_TOUCH_L) == LOW ? 1 : 0);
    Serial.print(F("|R:"));
    Serial.println(digitalRead(PIN_TOUCH_R) == LOW ? 1 : 0);
}

static void handleSeek() {
    // SEEK X|Y <maxSteps>  — drive motor toward contact; stop and report position on touch
    int8_t ax = parseAxis(1);
    if ((ax != AXIS_X && ax != AXIS_Y) || tokenCount < 3) { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    long    maxSteps = tokenLong(2);
    uint8_t pin      = (ax == AXIS_X) ? PIN_TOUCH_L : PIN_TOUCH_R;

    replyACK();

    // Already touching — report position without moving
    if (digitalRead(pin) == LOW) {
        Serial.print(F("DONE:SEEK:"));
        Serial.print((char)(ax == AXIS_X ? 'X' : 'Y'));
        Serial.print(':');
        Serial.println(motorsGetPos((uint8_t)ax));
        ledSetState(LED_IDLE);
        return;
    }

    // Drive in the "extend toward peg" direction.
    // MOVE AZ is differential: X extends in az_map_x direction, Y *retracts* in az_map_y direction.
    // For SEEK both motors must extend, so both use the az_map_x sign
    // (az_map_y is always -az_map_x for a differential mechanism, so az_map_x = -az_map_y = Y extend dir).
    motorsEnable();
    motorsMove((uint8_t)ax, maxSteps * (long)gConfig.az_map_x);
    motionStartSeek((uint8_t)ax, pin);
    ledSetState(LED_MOVING);
}

// ── HOME AZ handler ───────────────────────────────────────────────────────────

static void handleHomeAz() {
    // HOME AZ — drive both X and Y toward peg contact simultaneously.
    // Uses max_approach_steps as travel limit (same as MOVE AZ).
    // Each axis stops as soon as its touch pin fires.
    // Axes already in contact at start are treated as immediately homed.
    // Once both touch, both are driven HOME_PRELOAD steps further together (1.3) — unless both
    // touched at start, so a repeated HOME doesn't stack preloads.
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    bool touchL = touchIsLeft();    // debounced, as the state machine reads them (1.3)
    bool touchR = touchIsRight();
    long maxSteps = gConfig.max_approach_steps;

    motorsEnable();
    // Both extend toward peg in the az_map_x direction (same as SEEK X/Y).
    if (!touchL) motorsMove(AXIS_X, maxSteps * (long)gConfig.az_map_x);
    if (!touchR) motorsMove(AXIS_Y, maxSteps * (long)gConfig.az_map_x);

    motionStartHomeAz(touchL, touchR);
    ledSetState(LED_MOVING);
    // Start positions (1.2): with DONE's end positions this gives each screw's travel to contact.
    Serial.print(F("DBG:HOME:AZ:START:touchL="));  Serial.print(touchL);
    Serial.print(F(",touchR="));                   Serial.print(touchR);
    Serial.print(F(",X="));                        Serial.print(motorsGetPos(AXIS_X));
    Serial.print(F(",Y="));                        Serial.println(motorsGetPos(AXIS_Y));
    replyACK();
}

// ── Motion handlers ───────────────────────────────────────────────────────────

static void handleMoveAzDirected() {
    // MOVE AZ L|R <steps>
    // L = TPAA "left": Y (right screw) pushes the peg, X (left screw) retracts.
    // R = TPAA "right": X (left screw) pushes the peg, Y (right screw) retracts.
    // Firmware handles approach-to-contact and push in one command.
    if (tokenCount < 4) { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    bool isLeft = tokenIs(2, "L");
    long steps  = tokenLong(3);
    if (steps <= 0) { replyErr(F("ARGS")); return; }

    uint8_t pushAxis, retractAxis;
    uint8_t contactPin, retractPin;
    int8_t  pushSign, retractSign;

    if (isLeft) {
        // Y (right) extends toward peg from the right side.
        // Y's extend direction = -az_map_y  (az_map_y is Y's multiplier for a
        // positive MOVE AZ; "extend" is the opposite of MOVE AZ's Y direction).
        // X retracts: opposite of its MOVE AZ direction → -az_map_x.
        pushAxis     = AXIS_Y;
        retractAxis  = AXIS_X;
        contactPin   = PIN_TOUCH_R;
        retractPin   = PIN_TOUCH_L;
        pushSign     = (int8_t)(-gConfig.az_map_y);
        retractSign  = (int8_t)(-gConfig.az_map_x);
    } else {
        // X (left) extends toward peg from the left side.
        // X's extend direction = az_map_x.
        // Y retracts: az_map_y direction (which is -az_map_x for standard config).
        pushAxis     = AXIS_X;
        retractAxis  = AXIS_Y;
        contactPin   = PIN_TOUCH_L;
        retractPin   = PIN_TOUCH_R;
        pushSign     = gConfig.az_map_x;
        retractSign  = gConfig.az_map_y;
    }

    // Optional simultaneous ALT move: MOVE AZ L <steps> ALT UP|DOWN <altSteps>
    // Token layout: [0]=MOVE [1]=AZ [2]=L|R [3]=steps [4]=ALT [5]=UP|DOWN [6]=altSteps
    bool hasAlt   = tokenCount >= 7 && tokenIs(4, "ALT")
                    && (tokenIs(5, "UP") || tokenIs(5, "DOWN"));
    bool altUp    = hasAlt && tokenIs(5, "UP");
    long altSteps = hasAlt ? tokenLong(6) : 0;

    if (hasAlt && altSteps <= 0) { replyErr(F("ARGS")); return; }

    motorsEnable();

    // Start AZ directed state machine (X/Y axes) — it issues the push/retract
    // approach moves itself based on current touch state.
    motionStartAzDir(pushAxis, retractAxis, contactPin, retractPin,
                     pushSign, retractSign, steps,
                     isLeft ? 'L' : 'R', gConfig.max_approach_steps);

    // Optionally start ALT move simultaneously (Z axis — independent of X/Y)
    if (hasAlt) {
        long zSteps = altUp ? ((long)gConfig.alt_up_sign * altSteps)
                             : ((long)(-gConfig.alt_up_sign) * altSteps);
        motorsMove(AXIS_Z, zSteps);
        motionStartWithPos(0b100, altUp ? "ALT:UP" : "ALT:DOWN", AXIS_Z);
    }

    ledSetState(LED_MOVING);
    replyACK();
}

static void handleMoveAltDirected() {
    // MOVE ALT UP|DOWN <steps>
    // Direction is TPAA-reported: UP/DOWN map to physical Z sign via alt_up_sign config.
    if (tokenCount < 4) { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    bool isUp  = tokenIs(2, "UP");
    bool isDown = tokenIs(2, "DOWN");
    if (!isUp && !isDown) { replyErr(F("ARGS")); return; }

    long steps = tokenLong(3);
    if (steps <= 0) { replyErr(F("ARGS")); return; }

    long zSteps = isUp ? ((long)gConfig.alt_up_sign * steps)
                        : ((long)(-gConfig.alt_up_sign) * steps);

    motorsEnable();
    motorsMove(AXIS_Z, zSteps);
    motionStartWithPos(0b100, isUp ? "ALT:UP" : "ALT:DOWN", AXIS_Z);
    ledSetState(LED_MOVING);
    replyACK();
}

static void handleMoveAz() {
    // MOVE AZ <steps> [ALT <steps>]
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    long azSteps  = tokenLong(2);
    bool hasAlt   = tokenCount >= 5 && tokenIs(3, "ALT");
    long altSteps = hasAlt ? tokenLong(4) : 0;

    motorsEnable();
    motorsMove(AXIS_X, azSteps * gConfig.az_map_x);
    motorsMove(AXIS_Y, azSteps * gConfig.az_map_y);
    if (hasAlt) motorsMove(AXIS_Z, altSteps);

    uint8_t mask = 0b011;
    if (hasAlt) mask |= 0b100;
    motionStart(mask, hasAlt ? "AZ,ALT" : "AZ");
    ledSetState(LED_MOVING);
    replyACK();
}

static void handleMoveAlt() {
    if (tokenCount < 3) { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    motorsEnable();
    motorsMove(AXIS_Z, tokenLong(2));
    motionStart(0b100, "ALT");
    ledSetState(LED_MOVING);
    replyACK();
}

static void handleJog() {
    // JOG X/Y/Z <steps>
    int8_t ax = parseAxis(1);
    if (ax < 0 || tokenCount < 3) { replyErr(F("ARGS")); return; }
    if (motionIsActive()) { replyErr(F("BUSY")); return; }

    motorsEnable();
    motorsMove(ax, tokenLong(2));
    motionStart(1 << ax, tokens[1]);
    ledSetState(LED_MOVING);
    replyACK();
}

// ── Dispatch ──────────────────────────────────────────────────────────────────

void serialDispatch(char* buf, uint8_t len) {
    tokenise(buf);
    if (tokenCount == 0) return;

    ledSetState(LED_IDLE); // clear error state on any valid input attempt

    if      (tokenIs(0, "IDENTIFY"))                      handleIdentify();
    else if (tokenIs(0, "STATUS"))                        handleStatus();
    else if (tokenIs(0, "STOP"))                          handleStop();
    else if (tokenIs(0, "RESET"))                         handleReset();
    else if (tokenIs(0, "RELEASE"))                       handleRelease();
    else if (tokenIs(0, "GET")  && tokenIs(1, "POS"))     handleGetPos();
    else if (tokenIs(0, "GET")  && tokenIs(1, "CONFIG"))  handleGetConfig();
    else if (tokenIs(0, "GET")  && tokenIs(1, "BACKLASH"))handleGetBacklash();
    // GET/SET/TEST TMC are off: the drivers are DRV8825 (no UART), and the TMC2208 code drives D9 and
    // reconfigures D10, which is the right contact pad (PIN_TOUCH_R). Re-enable only with TMC2208 drivers
    // and PIN_TMC_RX moved to a free pin.
    // else if (tokenIs(0, "GET")  && tokenIs(1, "TMC"))     tmcPrintStatus();
    // else if (tokenIs(0, "SET")  && tokenIs(1, "TMC"))     tmcApply();
    // else if (tokenIs(0, "TEST") && tokenIs(1, "TMC"))     tmcLoopbackTest();
    else if (tokenIs(0, "MOVE") && tokenIs(1, "AZ")  && (tokenIs(2, "L") || tokenIs(2, "R")))
                                                           handleMoveAzDirected();
    else if (tokenIs(0, "MOVE") && tokenIs(1, "ALT") && (tokenIs(2, "UP") || tokenIs(2, "DOWN")))
                                                           handleMoveAltDirected();
    else if (tokenIs(0, "MOVE") && tokenIs(1, "AZ"))      handleMoveAz();
    else if (tokenIs(0, "MOVE") && tokenIs(1, "ALT"))     handleMoveAlt();
    else if (tokenIs(0, "JOG"))                           handleJog();
    else if (tokenIs(0, "HOME") && tokenIs(1, "AZ"))       handleHomeAz();
    else if (tokenIs(0, "SEEK"))                          handleSeek();
    else if (tokenIs(0, "GET") && tokenIs(1, "TOUCH"))    handleGetTouch();
    else if (tokenIs(0, "TEST"))                          handleTest();
    else if (tokenIs(0, "SET") && tokenIs(1, "SPEED"))         handleSetSpeed();
    else if (tokenIs(0, "SET") && tokenIs(1, "ACCEL"))         handleSetAccel();
    else if (tokenIs(0, "SET") && tokenIs(1, "MICROSTEP_CFG")) handleSetMicrostep();
    else if (tokenIs(0, "SET") && tokenIs(1, "AZ_MAP"))        handleSetAzMap();
    else if (tokenIs(0, "SET") && tokenIs(1, "BACKLASH"))      handleSetBacklash();
    else if (tokenIs(0, "SET") && tokenIs(1, "LASTDIR"))       handleSetLastDir();
    else if (tokenIs(0, "SET") && tokenIs(1, "LED"))           handleSetLed();
    else if (tokenIs(0, "SET") && tokenIs(1, "MAX_APPROACH"))  handleSetMaxApproach();
    else if (tokenIs(0, "SET") && tokenIs(1, "ALT_UP_SIGN"))   handleSetAltUpSign();
    else if (tokenIs(0, "SET") && tokenIs(1, "HOME_PRELOAD"))  handleSetHomePreload();
    else replyErr(F("UNKNOWN"));
}

// ── Serial update (called every loop) ────────────────────────────────────────

void serialUpdate() {
    while (Serial.available()) {
        char c = Serial.read();
        if (c == '\r') continue;
        if (c == '\n') {
            sBuf[sBufLen] = '\0';
            if (sBufLen > 0) serialDispatch(sBuf, sBufLen);
            sBufLen = 0;
            return;
        }
        if (sBufLen >= SERIAL_BUF_SIZE - 1) {
            replyErr(F("OVERFLOW"));
            sBufLen = 0;
            return;
        }
        sBuf[sBufLen++] = c;
    }
}
