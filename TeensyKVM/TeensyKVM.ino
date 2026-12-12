#include <USBHost_t36.h>
#include <Keyboard.h>
#include <Mouse.h>
#include <EEPROM.h>

USBHost myusb;
USBSerial serialHost(myusb);  // Prolific USB-Serial adapter

#define KEYPAD_SEPARATOR 0x56

String _inputBuffer;

// What the server is doing; exactly one of the red, yellow and green LEDs shows it.
enum ServerState { SERVER_DISCONNECTED, SERVER_PAUSED, SERVER_SENDING };
ServerState _serverState;

boolean _jigglerEnabled;
// The jiggler switch's latest raw reading and since when; see pollJigglerSwitch.
const unsigned long SWITCH_DEBOUNCE_MS = 50;
bool _switchReading;
unsigned long _switchReadingSince;
// Jiggler: keeps the target awake through short breaks (bathroom, lunch) without locking.
// Each gap between jiggles is random, so there's no fixed rhythm, and each jiggle moves the pointer a few
// pixels and back so it doesn't drift. After the give-up time (an hour by default) with no real input it
// stops, so the target still locks normally if you've actually left.
volatile unsigned long _lastInput;
volatile unsigned long _lastJiggle;
unsigned long _nextJiggleDelay;
// For the server's Debug window: jiggles since power-up and when the last one started.
unsigned long _jiggleCount;
unsigned long _lastJiggleAt;
// Set from the server's Settings window and kept in EEPROM, so they apply without the server running.
// These are the defaults until the server sends something else.
const unsigned long DEFAULT_JIGGLE_MIN_GAP_S = 90;     // 1.5 minutes
const unsigned long DEFAULT_JIGGLE_MAX_GAP_S = 270;    // 4.5 minutes (Teams goes Away at ~5)
const unsigned long DEFAULT_JIGGLE_GIVE_UP_MIN = 60;   // 1 hour without real input
// Anything outside these is ignored. Must match JigglerSettings.cs.
const unsigned long JIGGLE_GAP_S_MIN = 5, JIGGLE_GAP_S_MAX = 3600;
const unsigned long JIGGLE_GIVE_UP_MIN_MIN = 1, JIGGLE_GIVE_UP_MIN_MAX = 1440;
unsigned long _jiggleMinDelay;
unsigned long _jiggleMaxDelay;
unsigned long _jiggleGiveUpAfter;
// How each jiggle moves. Set from the server's Settings window along with the timings; must match JigglerSettings.cs.
enum JiggleStyle { STYLE_GLIDE = 0, STYLE_JUMP = 1, STYLE_KEY_PRESS = 2, STYLE_FULL_SIMULATION = 3 };
enum JiggleSpeed { SPEED_SLOW = 0, SPEED_NORMAL = 1, SPEED_FAST = 2, SPEED_MIXED = 3 };
// The speed of the jiggle in progress: the setting, or for Mixed one picked at random as each jiggle starts.
uint32_t _jiggleSpeed = SPEED_NORMAL;
const unsigned long JIGGLE_PIXELS_MIN = 1, JIGGLE_PIXELS_MAX = 50;

// Jiggler settings, as kept in RAM and in EEPROM. The marker tells a saved copy from a blank or reused EEPROM.
// Each older version's layout is the start of this one: "JIG1" had only the three timings, "JIG2" everything
// up to the speed.
const uint32_t JIGGLER_SETTINGS_MARKER_V1 = 0x4A494731; // "JIG1"
const uint32_t JIGGLER_SETTINGS_MARKER_V2 = 0x4A494732; // "JIG2"
const uint32_t JIGGLER_SETTINGS_MARKER = 0x4A494733;    // "JIG3"
const int JIGGLER_SETTINGS_ADDRESS = 0;
struct JigglerSettings {
  uint32_t marker;
  uint32_t minGapSeconds;
  uint32_t maxGapSeconds;
  uint32_t giveUpMinutes;
  uint32_t style;
  uint32_t minPixels;
  uint32_t maxPixels;
  uint32_t returnToStart; // 0 or 1
  uint32_t speed;
  uint32_t pressF15;      // 0 or 1: also tap F15 after each mouse jiggle
};
JigglerSettings _jigglerSettings;

const JigglerSettings DEFAULT_JIGGLER_SETTINGS = {
  JIGGLER_SETTINGS_MARKER, DEFAULT_JIGGLE_MIN_GAP_S, DEFAULT_JIGGLE_MAX_GAP_S, DEFAULT_JIGGLE_GIVE_UP_MIN,
  STYLE_GLIDE, 2, 5, 1, SPEED_NORMAL, 0
};

// Full simulation: acts like a person using the mouse. Several long moves to other parts of the screen, each
// along a curve with a hand's slow-fast-slow speed and a little wobble, sometimes overshooting and correcting,
// with pauses of varying length between them. It lasts several seconds, so loop() runs it a step at a time
// rather than waiting on it: serial input keeps flowing, and real input stops it at once.
// Positions are relative to where the pointer was when it started. It doesn't return there afterwards (the
// Return to start setting doesn't apply): a person leaves the pointer wherever they last used it.
struct SimMove {
  float startX, startY;
  float ctrlX, ctrlY; // Bezier control point, off to one side of the straight line: bends the path
  float endX, endY;
  unsigned int steps, step;
};
SimMove _simMove;
bool _simActive;
bool _simMoving;          // false while pausing between moves
bool _simFromJiggleNow;   // keeps going with the switch off
bool _simCorrecting;      // a short move to fix an overshoot is next
int _simMovesLeft;
long _simX, _simY;        // where the pointer has been sent so far
long _simCorrectX, _simCorrectY;
unsigned long _simNextAt;
const unsigned long SIM_STEP_MS = 10;
// Stays within this of the start, so it wanders around one area of the screen instead of piling up at an edge.
const long SIM_RANGE_X = 600, SIM_RANGE_Y = 350;
const long SIM_MIN_DISTANCE = 150;

unsigned long _lastMessage;
// The server sends a heartbeat every second while running. If it goes quiet (unplugged, crashed), stop acting on
// stale state: release anything held so no key or button stays stuck down on the target.
const unsigned long _serverSilenceTimeout = 3000;

// Serial1 (FT232RL) speed. Must match TeensyBaudRate in the server (App.xaml.cs). 1 Mbaud divides exactly on
// both the FT232RL (which tops out at 3 Mbaud) and the Teensy, and leaves plenty of room for a fast mouse.
const unsigned long SERIAL1_BAUD_RATE = 1000000;
// The default 64-byte receive buffer overflows while the loop is busy (a jiggle takes about half a second).
uint8_t _serial1ReadBuffer[4096];
// Longest line kept; anything longer is noise (e.g. bytes at the wrong speed), so it's dropped.
const unsigned int MAX_LINE_LENGTH = 64;

//ground = C - Black
//RX1 = 0 Red
//TX1 = 1 Brown
// The red LED is shared with the FT232RL: its DTR pin and this pin each feed the LED through a diode (stripes
// joined at the LED), so it lights if either board is pulling high. The server drives DTR, which covers the
// Teensy having no power; this pin covers the FT232RL having none. Each lights it whenever green is off.
const uint8_t RED_LED_PIN = 2; // Red - not connected (shared with FT232RL DTR)
const uint8_t GREEN_LED_PIN = 3; // Green - connected and sending keys
const uint8_t YELLOW_LED_PIN = 4; // Yellow - connected and paused
const uint8_t SWITCH_PIN = 5; // Orange - Jiggler switch
const uint8_t BLUE_LED_PIN = 6; // Blue ring on the jiggler switch - Jiggler status

void setup() {
  Serial.begin(115200); // Debug
  Serial1.addMemoryForRead(_serial1ReadBuffer, sizeof(_serial1ReadBuffer));
  Serial1.begin(SERIAL1_BAUD_RATE); // FTDI
  myusb.begin();
  randomSeed(analogRead(A0) ^ micros()); // A0 is unconnected; its noise seeds the jiggle timing
  Keyboard.begin();
  Mouse.begin();

  pinMode(LED_BUILTIN, OUTPUT);
  pinMode(RED_LED_PIN, OUTPUT); //red
  pinMode(GREEN_LED_PIN, OUTPUT); //green
  pinMode(YELLOW_LED_PIN, OUTPUT); //yellow
  pinMode(BLUE_LED_PIN, OUTPUT); //blue
  pinMode(SWITCH_PIN, INPUT_PULLUP); //switch

  loadJigglerSettings();
  scheduleNextJiggle();
  _switchReading = digitalRead(SWITCH_PIN) == LOW;
  if (_switchReading)
    enableJiggler();
  else
    disableJiggler();
  _serverState = SERVER_SENDING; // Anything else, so setServerState below takes effect.
  setServerState(SERVER_DISCONNECTED);
}

void loop() {
  myusb.Task();
  
  unsigned long now = millis();

  while (Serial1.available() > 0) {
    char c = Serial1.read();
    if (c == '\n') {
      _lastMessage = now;

      // Heartbeats and settings aren't input: they prove the server is still there and say what it's doing,
      // but they don't postpone the jiggler.
      if (_inputBuffer.startsWith("?")) {
        // An over-long line (see below): noise, not a message.
      } else if (_inputBuffer.startsWith("8_")) {
        handleHeartbeat(_inputBuffer);
      } else if (_inputBuffer.startsWith("10_")) {
        handleJigglerSettings(_inputBuffer);
      } else if (_inputBuffer.startsWith("11_")) {
        // Jiggle Now, from the server's Debug window: one jiggle with the current settings, even if the switch
        // is off or the jiggler gave up, so the movement can be watched. Counts as a jiggle, not as input.
        // Ignored while a full simulation is still going.
        if (!_simActive) {
          jiggle();
          _simFromJiggleNow = _simActive;
          _lastJiggle = millis();
        }
      } else {
        // You're using it: get out of the way.
        if (_simActive)
          stopSimulation();
        digitalWrite(LED_BUILTIN, HIGH);  // Turn on LED when processing a message
        processMessage(_inputBuffer);
        _lastInput = now;
        _lastJiggle = now;
      }
      _inputBuffer = "";
    } else if (_inputBuffer.length() < MAX_LINE_LENGTH) {
      _inputBuffer += c;
    } else {
      // Too long to be a real message: mark it so the whole line is thrown away at its '\n'.
      _inputBuffer = "?";
    }
  }

  if (_serverState != SERVER_DISCONNECTED && now - _lastMessage >= _serverSilenceTimeout) {
    Serial.println("Server went silent");
    setServerState(SERVER_DISCONNECTED);
  }

  pollJigglerSwitch();

  // Fresh time: handling messages and the switch may have taken a moment.
  unsigned long jiggleNow = millis();
  if (_simActive) {
    // Turning the switch off stops it, unless it came from Jiggle Now.
    if (!_jigglerEnabled && !_simFromJiggleNow)
      stopSimulation();
    else if ((long)(jiggleNow - _simNextAt) >= 0)
      simulationTick();
  } else if (_jigglerEnabled && jiggleNow - _lastInput < _jiggleGiveUpAfter && jiggleNow - _lastJiggle >= _nextJiggleDelay){
    jiggle();
    _simFromJiggleNow = false;
    _lastJiggle = millis();
    scheduleNextJiggle();
  }

  updateJiggleLed();

  digitalWrite(LED_BUILTIN, LOW);
}

// Blue LED: off = jiggler disabled, steady = jiggling as needed, flashing = enabled but gave up after the
// give-up time without real input (the target will lock). Real input or turning the switch on again restarts it.
const unsigned long _jiggleGaveUpFlashMs = 500;

void updateJiggleLed(){
  unsigned long t = millis();
  bool gaveUp = _jigglerEnabled && t - _lastInput >= _jiggleGiveUpAfter;

  if (gaveUp)
    digitalWrite(BLUE_LED_PIN, (t / _jiggleGaveUpFlashMs) % 2 ? HIGH : LOW);
  else
    digitalWrite(BLUE_LED_PIN, _jigglerEnabled ? HIGH : LOW);
}

// The switch is polled and debounced here rather than handled in an interrupt. The interrupt fired on every
// edge, including bounce and electrical noise on the line, and each one restarted the jiggle and give-up timers,
// so a noisy line kept the jiggler from ever jiggling. Now only a reading that holds steady, and differs from
// the current state, turns the jiggler on or off.
void pollJigglerSwitch(){
  bool on = digitalRead(SWITCH_PIN) == LOW;
  unsigned long t = millis();

  if (on != _switchReading) {
    _switchReading = on;
    _switchReadingSince = t;
    return;
  }

  if (on != _jigglerEnabled && t - _switchReadingSince >= SWITCH_DEBOUNCE_MS) {
    if (on)
      enableJiggler();
    else
      disableJiggler();
  }
}

void scheduleNextJiggle(){
  _nextJiggleDelay = random(_jiggleMinDelay, _jiggleMaxDelay + 1);
}

bool jigglerTimingsValid(const JigglerSettings &s) {
  return s.minGapSeconds >= JIGGLE_GAP_S_MIN && s.minGapSeconds <= JIGGLE_GAP_S_MAX
      && s.maxGapSeconds >= JIGGLE_GAP_S_MIN && s.maxGapSeconds <= JIGGLE_GAP_S_MAX
      && s.maxGapSeconds >= s.minGapSeconds
      && s.giveUpMinutes >= JIGGLE_GIVE_UP_MIN_MIN && s.giveUpMinutes <= JIGGLE_GIVE_UP_MIN_MAX;
}

bool jigglerSettingsValid(const JigglerSettings &s) {
  return jigglerTimingsValid(s)
      && s.style <= STYLE_FULL_SIMULATION
      && s.minPixels >= JIGGLE_PIXELS_MIN && s.minPixels <= JIGGLE_PIXELS_MAX
      && s.maxPixels >= JIGGLE_PIXELS_MIN && s.maxPixels <= JIGGLE_PIXELS_MAX
      && s.maxPixels >= s.minPixels
      && s.returnToStart <= 1
      && s.speed <= SPEED_MIXED
      && s.pressF15 <= 1;
}

void applyJigglerSettings(const JigglerSettings &s) {
  _jigglerSettings = s;
  _jigglerSettings.marker = JIGGLER_SETTINGS_MARKER;
  _jiggleMinDelay = s.minGapSeconds * 1000UL;
  _jiggleMaxDelay = s.maxGapSeconds * 1000UL;
  _jiggleGiveUpAfter = s.giveUpMinutes * 60UL * 1000UL;
}

void loadJigglerSettings() {
  JigglerSettings stored;
  EEPROM.get(JIGGLER_SETTINGS_ADDRESS, stored);

  if (stored.marker == JIGGLER_SETTINGS_MARKER && jigglerSettingsValid(stored)) {
    applyJigglerSettings(stored);
    return;
  }

  JigglerSettings settings = DEFAULT_JIGGLER_SETTINGS;
  if (stored.marker == JIGGLER_SETTINGS_MARKER_V2) {
    // Saved before Press F15 existed: keep everything else.
    stored.pressF15 = 0;
    if (jigglerSettingsValid(stored)) {
      applyJigglerSettings(stored);
      return;
    }
  }
  if (stored.marker == JIGGLER_SETTINGS_MARKER_V1 && jigglerTimingsValid(stored)) {
    // Saved before the movement settings existed: keep its timings.
    settings.minGapSeconds = stored.minGapSeconds;
    settings.maxGapSeconds = stored.maxGapSeconds;
    settings.giveUpMinutes = stored.giveUpMinutes;
  }
  applyJigglerSettings(settings);
}

// "10_<min gap s>_<max gap s>_<give-up min>_<style>_<min px>_<max px>_<return 0|1>_<speed>_<press F15 0|1>"
// from the server's Settings window. The server sends it whenever the Teensy starts answering, so it's only written
// to EEPROM when something actually changed. Fields after the give-up time may be missing; those keep their current values.
void handleJigglerSettings(const String &msg) {
  const int MAX_FIELDS = 9;
  long fields[MAX_FIELDS];
  int count = 0;
  int start = msg.indexOf('_') + 1;
  while (start > 0 && count < MAX_FIELDS) {
    int end = msg.indexOf('_', start);
    fields[count++] = (end == -1 ? msg.substring(start) : msg.substring(start, end)).toInt();
    start = end + 1;
  }
  if (count < 3)
    return;
  for (int i = 0; i < count; i++)
    if (fields[i] < 0)
      return;

  JigglerSettings settings = _jigglerSettings;
  uint32_t *target[MAX_FIELDS] = { &settings.minGapSeconds, &settings.maxGapSeconds, &settings.giveUpMinutes,
    &settings.style, &settings.minPixels, &settings.maxPixels, &settings.returnToStart, &settings.speed,
    &settings.pressF15 };
  for (int i = 0; i < count; i++)
    *target[i] = (uint32_t)fields[i];

  if (!jigglerSettingsValid(settings) || memcmp(&settings, &_jigglerSettings, sizeof(settings)) == 0)
    return;

  bool timingsChanged = settings.minGapSeconds != _jigglerSettings.minGapSeconds
      || settings.maxGapSeconds != _jigglerSettings.maxGapSeconds;
  applyJigglerSettings(settings);
  if (timingsChanged)
    scheduleNextJiggle();

  EEPROM.put(JIGGLER_SETTINGS_ADDRESS, _jigglerSettings);

  Serial.print("jiggler settings: ");
  Serial.println(msg);
}

void enableJiggler(){
  // Start the give-up time from when the switch is flipped, not from the last input.
  _lastInput = millis();
  _lastJiggle = millis();
  _jigglerEnabled = true;
  digitalWrite(BLUE_LED_PIN, HIGH); 
  Serial.println("jiggler enabled");
}

void disableJiggler(){
  _jigglerEnabled = false;
  digitalWrite(BLUE_LED_PIN, LOW); 
  Serial.println("jiggler disabled");
}

// Pause between one-pixel steps when gliding.
void glideStepDelay() {
  switch (_jiggleSpeed) {
    case SPEED_SLOW: delay(random(25, 60)); break;
    case SPEED_FAST: delay(random(2, 8)); break;
    default: delay(random(8, 25)); break;
  }
}

// Moves the pointer `pixels` in direction (dx, dy), each -1, 0 or 1: one pixel at a time, or all at once.
void jiggleMove(int dx, int dy, int pixels) {
  if (_jigglerSettings.style == STYLE_JUMP) {
    Mouse.move(dx * pixels, dy * pixels);
    return;
  }

  for (int i = 0; i < pixels; i++) {
    Mouse.move(dx, dy);
    glideStepDelay();
  }
}

// One jiggle, as set in the server's Settings window: move a few pixels in a random direction (then usually back,
// so the pointer doesn't drift), or tap F15, a key that does nothing but still counts as input.
void jiggle(){
  Serial.println("jiggle");
  _jiggleCount++;
  _lastJiggleAt = millis();
  _jiggleSpeed = _jigglerSettings.speed == SPEED_MIXED ? random(SPEED_SLOW, SPEED_FAST + 1) : _jigglerSettings.speed;

  if (_jigglerSettings.style == STYLE_KEY_PRESS) {
    tapF15();
    blinkJiggleLed();
    return;
  }

  if (_jigglerSettings.style == STYLE_FULL_SIMULATION) {
    // Runs from loop() from here on; it blinks when it's done.
    startSimulation();
    return;
  }

  int dx = random(-1, 2); // -1, 0, 1
  int dy = random(-1, 2);
  if (dx == 0 && dy == 0)
    dx = random(0, 2) ? 1 : -1;

  int pixels = random(_jigglerSettings.minPixels, _jigglerSettings.maxPixels + 1);

  jiggleMove(dx, dy, pixels);

  if (_jigglerSettings.returnToStart) {
    delay(random(60, 200));
    jiggleMove(-dx, -dy, pixels);
  }

  pressF15IfSet();
  blinkJiggleLed();
}

void startSimulation() {
  Serial.println("full simulation");
  _simActive = true;
  _simCorrecting = false;
  _simX = _simY = 0;
  _simMovesLeft = random(3, 8); // 3 to 7 moves
  beginNextSimMove();
}

// Real input arrived (or the switch went off): leave the pointer where it is.
void stopSimulation() {
  Serial.println("full simulation stopped");
  _simActive = false;
}

void finishSimulation() {
  _simActive = false;
  // The gap to the next jiggle counts from the end, not the start.
  _lastJiggle = millis();
  pressF15IfSet();
  blinkJiggleLed();
}

// After a mouse jiggle (not a stopped simulation), if the Settings window's Press F15 after jiggle is on.
void pressF15IfSet() {
  if (_jigglerSettings.pressF15) {
    delay(random(80, 250));
    tapF15();
  }
}

void simulationTick() {
  if (!_simMoving) {
    beginNextSimMove();
    return;
  }

  simStep();
  // From now rather than from the last step, so a slow pass through loop() doesn't cause a burst to catch up.
  _simNextAt = millis() + SIM_STEP_MS;
  if (_simMove.step < _simMove.steps)
    return;

  // That move is done. What comes next, and after what pause?
  if (_simCorrecting) {
    // Fixing an overshoot happens quickly, as a hand does.
    pauseSimulation(random(40, 140));
  } else if (--_simMovesLeft > 0) {
    // Sometimes straight on to the next spot, sometimes a moment, sometimes a few seconds' look.
    int r = random(100);
    if (r < 30)
      pauseSimulation(random(0, 150));
    else if (r < 75)
      pauseSimulation(random(300, 1500));
    else
      pauseSimulation(random(1500, 3500));
  } else {
    // It doesn't go back to where it started: a person leaves the pointer wherever they last used it.
    finishSimulation();
  }
}

void pauseSimulation(unsigned long ms) {
  _simMoving = false;
  _simNextAt = millis() + ms;
}

void beginNextSimMove() {
  if (_simCorrecting) {
    _simCorrecting = false;
    beginSimMove(_simCorrectX, _simCorrectY);
    return;
  }

  // Somewhere else in the area, far enough away to be a real move.
  long x = 0, y = 0;
  for (int attempt = 0; attempt < 10; attempt++) {
    x = random(-SIM_RANGE_X, SIM_RANGE_X + 1);
    y = random(-SIM_RANGE_Y, SIM_RANGE_Y + 1);
    float dx = x - _simX, dy = y - _simY;
    if (sqrtf(dx * dx + dy * dy) >= SIM_MIN_DISTANCE)
      break;
  }

  // About a quarter of the time, sail a little past it and come back.
  if (random(100) < 25) {
    float overshoot = 1.0f + random(4, 11) / 100.0f;
    _simCorrectX = x;
    _simCorrectY = y;
    _simCorrecting = true;
    x = _simX + lroundf((x - _simX) * overshoot);
    y = _simY + lroundf((y - _simY) * overshoot);
  }

  beginSimMove(x, y);
}

// How long a move takes, per pixel, on top of a fixed start-up time: longer moves take longer, but not in proportion.
float simMsPerPixel() {
  switch (_jiggleSpeed) {
    case SPEED_SLOW: return 2.2f;
    case SPEED_FAST: return 0.6f;
    default: return 1.2f;
  }
}

void beginSimMove(long toX, long toY) {
  SimMove &m = _simMove;
  m.startX = _simX;
  m.startY = _simY;
  m.endX = toX;
  m.endY = toY;

  float dx = m.endX - m.startX, dy = m.endY - m.startY;
  float distance = sqrtf(dx * dx + dy * dy);

  // Bend the path: a control point part way along, pushed off to one side by up to a third of the distance.
  float along = random(25, 76) / 100.0f;
  float bend = distance > 0 ? random(-33, 34) / 100.0f * distance : 0;
  float nx = distance > 0 ? -dy / distance : 0, ny = distance > 0 ? dx / distance : 0;
  m.ctrlX = m.startX + dx * along + nx * bend;
  m.ctrlY = m.startY + dy * along + ny * bend;

  // With Mixed, each move gets its own speed, as a person's moves vary.
  if (_jigglerSettings.speed == SPEED_MIXED)
    _jiggleSpeed = random(SPEED_SLOW, SPEED_FAST + 1);
  float durationMs = (150 + distance * simMsPerPixel()) * random(80, 121) / 100.0f;
  m.steps = max(1, (int)(durationMs / SIM_STEP_MS));
  m.step = 0;

  _simMoving = true;
  _simNextAt = millis();
}

void simStep() {
  SimMove &m = _simMove;
  m.step++;
  float t = (float)m.step / m.steps;
  // Minimum-jerk easing, which is how arms move: slow start, fast middle, slow finish.
  float e = t * t * t * (10 + t * (-15 + 6 * t));
  float u = 1 - e;
  float x = u * u * m.startX + 2 * u * e * m.ctrlX + e * e * m.endX;
  float y = u * u * m.startY + 2 * u * e * m.ctrlY + e * e * m.endY;

  // A little wobble on the way, none on the last step so it lands where it meant to.
  if (m.step < m.steps) {
    x += random(-10, 11) / 10.0f;
    y += random(-10, 11) / 10.0f;
  }

  long toX = lroundf(x), toY = lroundf(y);
  simMoveBy(toX - _simX, toY - _simY);
  _simX = toX;
  _simY = toY;
}

// Mouse.move takes -127..127 per report.
void simMoveBy(long dx, long dy) {
  while (dx != 0 || dy != 0) {
    long stepX = constrain(dx, -127, 127), stepY = constrain(dy, -127, 127);
    Mouse.move(stepX, stepY);
    dx -= stepX;
    dy -= stepY;
  }
}

// Two quick blinks of the yellow LED (which is otherwise steady on while the jiggler is enabled).
void blinkJiggleLed(){
  for (int i = 0; i < 2; i++) {
    digitalWrite(BLUE_LED_PIN, LOW);
    delay(120);
    digitalWrite(BLUE_LED_PIN, HIGH);
    delay(120);
  }

  // Back to showing whether the jiggler is on.
  digitalWrite(BLUE_LED_PIN, _jigglerEnabled ? HIGH : LOW);
}

// Lock state bits in keyboard_leds, which the target PC sets to tell its keyboards which lock LEDs to light.
const uint8_t LED_NUM_LOCK = 0x01;
const uint8_t LED_CAPS_LOCK = 0x02;
const uint8_t LED_SCROLL_LOCK = 0x04;
const uint8_t LED_LOCK_MASK = LED_NUM_LOCK | LED_CAPS_LOCK | LED_SCROLL_LOCK;
const unsigned long LOCK_LED_TIMEOUT_MS = 100;

// F15 does nothing, but still counts as input, for programs that only watch the keyboard.
void tapF15() {
  Keyboard.press(KEY_F15);
  delay(random(30, 80));
  Keyboard.release(KEY_F15);
}

void tapKey(int key) {
  Keyboard.press(key);
  Keyboard.release(key);
}

// Make the target's lock keys match the server's. serverState uses the server's LockKeyStates bits:
// 1 = CapsLock, 2 = NumLock, 4 = ScrollLock.
void syncLockKeys(int serverState) {
  uint8_t desired = 0;
  if (serverState & 1) desired |= LED_CAPS_LOCK;
  if (serverState & 2) desired |= LED_NUM_LOCK;
  if (serverState & 4) desired |= LED_SCROLL_LOCK;

  // Toggle only the keys whose state differs on the target.
  uint8_t different = (keyboard_leds ^ desired) & LED_LOCK_MASK;
  if (different == 0)
    return;

  if (different & LED_CAPS_LOCK) tapKey(KEY_CAPS_LOCK);
  if (different & LED_NUM_LOCK) tapKey(KEY_NUM_LOCK);
  if (different & LED_SCROLL_LOCK) tapKey(KEY_SCROLL_LOCK);

  // Give the target a moment to report its new state, so a sync right behind this one
  // doesn't see the old state and toggle the same key back.
  unsigned long start = millis();
  while (((keyboard_leds ^ desired) & LED_LOCK_MASK) != 0 && millis() - start < LOCK_LED_TIMEOUT_MS)
    myusb.Task();
}

// Windows scroll deltas come in 120ths of a notch; USB mice report whole notches. Touchpads and smooth
// wheels send fractions of a notch, so keep the leftover and add it to the next delta instead of dropping it.
int _verticalScrollRemainder;
int _horizontalScrollRemainder;

int takeScrollNotches(int &remainder, int delta) {
  int total = remainder + delta;
  int notches = constrain(total / 120, -127, 127);
  remainder = total - notches * 120;
  return notches;
}

void processMessage(String msg) {
  Serial.println(msg);
  int firstSep = msg.indexOf('_');
  if (firstSep == -1)
   return;

  int type = msg.substring(0, firstSep).toInt();
  String data = msg.substring(firstSep + 1);

  switch (type) {
    case 0: { // KeyDown
      int vk = data.toInt();
      int code = vkToHid(vk);
      if (code) {
        Keyboard.press(code);
      }
      break;
    }

    case 1: { // KeyUp
      int vk = data.toInt();
      int code = vkToHid(vk);
      if (code) {
        Keyboard.release(code);
      }
      break;
    }

    case 2: { // MouseMove dx_dy
      int sep = data.indexOf('_');
      if (sep == -1)
        return;

      int dx = data.substring(0, sep).toInt();
      int dy = data.substring(sep + 1).toInt();
      Mouse.move(dx, dy);
      break;
    }

    case 3: { // MouseDown
      long buttonFlags = data.toInt(); // Use long to accommodate large enum values

      if (buttonFlags & 0x100000) Mouse.press(MOUSE_LEFT);
      if (buttonFlags & 0x200000) Mouse.press(MOUSE_RIGHT);
      if (buttonFlags & 0x400000) Mouse.press(MOUSE_MIDDLE);
      if (buttonFlags & 0x800000) Mouse.press(MOUSE_BACK);
      if (buttonFlags & 0x1000000) Mouse.press(MOUSE_FORWARD);

      break;
    }

    case 4: { // MouseUp
      long buttonFlags = data.toInt(); // Use long to accommodate large enum values

      if (buttonFlags & 0x100000) Mouse.release(MOUSE_LEFT);
      if (buttonFlags & 0x200000) Mouse.release(MOUSE_RIGHT);
      if (buttonFlags & 0x400000) Mouse.release(MOUSE_MIDDLE);
      if (buttonFlags & 0x800000) Mouse.release(MOUSE_BACK);
      if (buttonFlags & 0x1000000) Mouse.release(MOUSE_FORWARD);

      break;
    }

    case 5: { // MouseWheel (vertical)
      int notches = takeScrollNotches(_verticalScrollRemainder, data.toInt());
      if (notches)
        Mouse.scroll(notches, 0);
      break;
    }

    case 9: { // MouseHWheel (horizontal, positive = right)
      int notches = takeScrollNotches(_horizontalScrollRemainder, data.toInt());
      if (notches)
        Mouse.scroll(0, notches);
      break;
    }

    case 6: { // LockKeySync
      syncLockKeys(data.toInt());
      break;
    }

    case 7: { // StateChange: 0 = paused, 1 = sending, 2 = disconnected
      switch (data.toInt()) {
        case 0: setServerState(SERVER_PAUSED); break;
        case 1: setServerState(SERVER_SENDING); break;
        case 2: setServerState(SERVER_DISCONNECTED); break;
      }
      break;
    }
  }
}

// The server sends "8_<n>_<server state>" every second: S = sending, P = paused, D = disconnected. The state
// is also sent as a StateChange when it changes; repeating it here puts things right within a second if
// that was missed, e.g. the Teensy restarted while the server was connected.
//
// Answers with "<heartbeat>_<usb state>" so the server can show whether the Teensy is alive. The server only
// displays it: going quiet (e.g. the target PC cut USB power) never disconnects anything.
//   R = ready: the target PC has set us up as a keyboard and mouse and is awake
//   S = the target PC has suspended the USB port (asleep)
//   U = no PC has set us up (e.g. powered from a charger)
void handleHeartbeat(const String &heartbeat) {
  int stateSep = heartbeat.indexOf('_', 2);
  if (stateSep != -1 && stateSep + 1 < (int)heartbeat.length()) {
    switch (heartbeat.charAt(stateSep + 1)) {
      case 'S': setServerState(SERVER_SENDING); break;
      case 'P': setServerState(SERVER_PAUSED); break;
      case 'D': setServerState(SERVER_DISCONNECTED); break;
    }
  }

  char state;
  if (usb_configuration == 0)
    state = 'U';
  else if (USB1_PORTSC1 & USB_PORTSC1_SUSP)
    state = 'S';
  else
    state = 'R';

  // Serial1 buffers the write, so this doesn't hold up the loop.
  Serial1.print(heartbeat);
  Serial1.print('_');
  Serial1.print(state);
  printJigglerStatus();
  Serial1.print('\n');
}

// Appended to each heartbeat reply, for the server's main window (switch) and Debug window (everything):
// "_<switch 0|1>_<O|W|J|G>_<s to next jiggle>_<s to give up>_<s since last jiggle, -1 if none>_<jiggle count>"
// then the settings in use, in the same order as the settings message. O = off, W = waiting to jiggle,
// J = jiggling now (a full simulation), G = gave up. Must match JigglerStatus.cs.
void printJigglerStatus() {
  unsigned long t = millis();
  bool gaveUp = t - _lastInput >= _jiggleGiveUpAfter;
  char jiggler = _simActive ? 'J' : !_jigglerEnabled ? 'O' : gaveUp ? 'G' : 'W';

  unsigned long sinceJiggle = t - _lastJiggle;
  long nextJiggleS = jiggler == 'W' && sinceJiggle < _nextJiggleDelay ? (_nextJiggleDelay - sinceJiggle + 999) / 1000 : 0;
  long giveUpS = gaveUp ? 0 : (_jiggleGiveUpAfter - (t - _lastInput) + 999) / 1000;
  long sinceLastS = _jiggleCount == 0 ? -1 : (long)((t - _lastJiggleAt) / 1000);

  const JigglerSettings &s = _jigglerSettings;
  long fields[] = {
    _jigglerEnabled ? 1 : 0, 0, nextJiggleS, giveUpS, sinceLastS, (long)_jiggleCount,
    (long)s.minGapSeconds, (long)s.maxGapSeconds, (long)s.giveUpMinutes, (long)s.style,
    (long)s.minPixels, (long)s.maxPixels, (long)s.returnToStart, (long)s.speed,
    (long)s.pressF15
  };
  for (unsigned int i = 0; i < sizeof(fields) / sizeof(fields[0]); i++) {
    Serial1.print('_');
    if (i == 1)
      Serial1.print(jiggler);
    else
      Serial1.print(fields[i]);
  }
}

void setServerState(ServerState state){
  if (state == _serverState)
    return;

  _serverState = state;
  Serial.println(state == SERVER_SENDING ? "Server sending" : state == SERVER_PAUSED ? "Server paused" : "Server disconnected");

  // The server won't send releases for anything held when it paused or stopped, so let go of everything.
  if (state != SERVER_SENDING) {
    Keyboard.releaseAll();
    Mouse.release(MOUSE_ALL);
  }

  digitalWrite(RED_LED_PIN, state == SERVER_DISCONNECTED ? HIGH : LOW);
  digitalWrite(YELLOW_LED_PIN, state == SERVER_PAUSED ? HIGH : LOW);
  digitalWrite(GREEN_LED_PIN, state == SERVER_SENDING ? HIGH : LOW);
}

int vkToHid(int vk) {
  switch (vk) {
    // Letters
    case 0x41: return KEY_A; case 0x42: return KEY_B; case 0x43: return KEY_C;
    case 0x44: return KEY_D; case 0x45: return KEY_E; case 0x46: return KEY_F;
    case 0x47: return KEY_G; case 0x48: return KEY_H; case 0x49: return KEY_I;
    case 0x4A: return KEY_J; case 0x4B: return KEY_K; case 0x4C: return KEY_L;
    case 0x4D: return KEY_M; case 0x4E: return KEY_N; case 0x4F: return KEY_O;
    case 0x50: return KEY_P; case 0x51: return KEY_Q; case 0x52: return KEY_R;
    case 0x53: return KEY_S; case 0x54: return KEY_T; case 0x55: return KEY_U;
    case 0x56: return KEY_V; case 0x57: return KEY_W; case 0x58: return KEY_X;
    case 0x59: return KEY_Y; case 0x5A: return KEY_Z;

    // Numbers
    case 0x30: return KEY_0; case 0x31: return KEY_1; case 0x32: return KEY_2;
    case 0x33: return KEY_3; case 0x34: return KEY_4; case 0x35: return KEY_5;
    case 0x36: return KEY_6; case 0x37: return KEY_7; case 0x38: return KEY_8;
    case 0x39: return KEY_9;

    // Numpad
    case 0x60: return KEYPAD_0; case 0x61: return KEYPAD_1; case 0x62: return KEYPAD_2;
    case 0x63: return KEYPAD_3; case 0x64: return KEYPAD_4; case 0x65: return KEYPAD_5;
    case 0x66: return KEYPAD_6; case 0x67: return KEYPAD_7; case 0x68: return KEYPAD_8;
    case 0x69: return KEYPAD_9; case 0x6A: return KEYPAD_ASTERIX; 
    case 0x6B: return KEYPAD_PLUS;  case 0x6C: return KEYPAD_SEPARATOR; 
    case 0x6D: return KEYPAD_MINUS; case 0x6E: return KEYPAD_PERIOD;
    case 0x6F: return KEYPAD_SLASH;

    // Controls
    case 0x08: return KEY_BACKSPACE;  case 0x09: return KEY_TAB;       case 0x0D: return KEY_ENTER;
    case 0x10: return KEY_LEFT_SHIFT; case 0x11: return KEY_LEFT_CTRL; case 0x12: return KEY_LEFT_ALT;
    case 0x1B: return KEY_ESC;        case 0x14: return KEY_CAPS_LOCK; case 0x20: return KEY_SPACE;
    case 0x2D: return KEY_INSERT;     case 0x2E: return KEY_DELETE;    case 0x21: return KEY_PAGE_UP;
    case 0x22: return KEY_PAGE_DOWN;  case 0x23: return KEY_END;       case 0x24: return KEY_HOME;
    case 0x25: return KEY_LEFT;       case 0x26: return KEY_UP;        case 0x27: return KEY_RIGHT;
    case 0x28: return KEY_DOWN;       case 0x2C: return KEY_PRINTSCREEN;

    // Function keys
    case 0x70: return KEY_F1; case 0x71: return KEY_F2;  case 0x72: return KEY_F3;  case 0x73: return KEY_F4;
    case 0x74: return KEY_F5; case 0x75: return KEY_F6;  case 0x76: return KEY_F7;  case 0x77: return KEY_F8;
    case 0x78: return KEY_F9; case 0x79: return KEY_F10; case 0x7A: return KEY_F11; case 0x7B: return KEY_F12;

    // OEM keys
    case 0xBA: return KEY_SEMICOLON;   case 0xBB: return KEY_EQUAL;      case 0xBC: return KEY_COMMA;
    case 0xBD: return KEY_MINUS;       case 0xBE: return KEY_PERIOD;     case 0xBF: return KEY_SLASH;
    case 0xC0: return KEY_TILDE;       case 0xDB: return KEY_LEFT_BRACE; case 0xDC: return KEY_BACKSLASH;
    case 0xDD: return KEY_RIGHT_BRACE; case 0xDE: return KEY_QUOTE;

    // Modifiers
    case 0xA0: return KEY_LEFT_SHIFT; case 0xA1: return KEY_RIGHT_SHIFT;
    case 0xA2: return KEY_LEFT_CTRL;  case 0xA3: return KEY_RIGHT_CTRL; // Right Ctrl is the server's bail-out key, so it isn't normally sent
    case 0xA4: return KEY_LEFT_ALT;   case 0xA5: return KEY_RIGHT_ALT;
    case 0x5B: return KEY_LEFT_GUI;   case 0x5C: return KEY_RIGHT_GUI;
    case 0x5D: return KEY_MENU;       case 0x13: return KEY_PAUSE;

    // Multimedia keys (Consumer HID)
    case 0xAD: return KEY_MEDIA_MUTE;       case 0xAE: return KEY_MEDIA_VOLUME_DEC; case 0xAF: return KEY_MEDIA_VOLUME_INC;
    case 0xB0: return KEY_MEDIA_NEXT_TRACK; case 0xB1: return KEY_MEDIA_PREV_TRACK; case 0xB2: return KEY_MEDIA_STOP;
    case 0xB3: return KEY_MEDIA_PLAY_PAUSE;

    default: return 0;
  }
}