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
// Jiggler: keeps the target awake through short breaks (bathroom, lunch) without locking.
// Each gap between jiggles is random, so there's no fixed rhythm, and each jiggle moves the pointer a few
// pixels and back so it doesn't drift. After the give-up time (an hour by default) with no real input it
// stops, so the target still locks normally if you've actually left.
volatile unsigned long _lastInput;
volatile unsigned long _lastJiggle;
unsigned long _nextJiggleDelay;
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
enum JiggleStyle { STYLE_GLIDE = 0, STYLE_JUMP = 1, STYLE_KEY_PRESS = 2 };
enum JiggleSpeed { SPEED_SLOW = 0, SPEED_NORMAL = 1, SPEED_FAST = 2 };
const unsigned long JIGGLE_PIXELS_MIN = 1, JIGGLE_PIXELS_MAX = 50;

// Jiggler settings, as kept in RAM and in EEPROM. The marker tells a saved copy from a blank or reused EEPROM.
// "JIG1" was the first version, which had only the three timings; its layout is the start of this one.
const uint32_t JIGGLER_SETTINGS_MARKER_V1 = 0x4A494731; // "JIG1"
const uint32_t JIGGLER_SETTINGS_MARKER = 0x4A494732;    // "JIG2"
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
};
JigglerSettings _jigglerSettings;

const JigglerSettings DEFAULT_JIGGLER_SETTINGS = {
  JIGGLER_SETTINGS_MARKER, DEFAULT_JIGGLE_MIN_GAP_S, DEFAULT_JIGGLE_MAX_GAP_S, DEFAULT_JIGGLE_GIVE_UP_MIN,
  STYLE_GLIDE, 2, 5, 1, SPEED_NORMAL
};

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
  attachInterrupt(digitalPinToInterrupt(SWITCH_PIN), evaluateJigglerSwitch, CHANGE);

  evaluateJigglerSwitch();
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
        jiggle();
        _lastJiggle = millis();
      } else {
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

  // Fresh time: the switch interrupt may have updated _lastInput/_lastJiggle after `now` was taken.
  unsigned long jiggleNow = millis();
  if (_jigglerEnabled && jiggleNow - _lastInput < _jiggleGiveUpAfter && jiggleNow - _lastJiggle >= _nextJiggleDelay){
    jiggle();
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

void evaluateJigglerSwitch(){
  if (digitalRead(SWITCH_PIN) == LOW)
    enableJiggler();
  else
    disableJiggler();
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
      && s.style <= STYLE_KEY_PRESS
      && s.minPixels >= JIGGLE_PIXELS_MIN && s.minPixels <= JIGGLE_PIXELS_MAX
      && s.maxPixels >= JIGGLE_PIXELS_MIN && s.maxPixels <= JIGGLE_PIXELS_MAX
      && s.maxPixels >= s.minPixels
      && s.returnToStart <= 1
      && s.speed <= SPEED_FAST;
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
  if (stored.marker == JIGGLER_SETTINGS_MARKER_V1 && jigglerTimingsValid(stored)) {
    // Saved before the movement settings existed: keep its timings.
    settings.minGapSeconds = stored.minGapSeconds;
    settings.maxGapSeconds = stored.maxGapSeconds;
    settings.giveUpMinutes = stored.giveUpMinutes;
  }
  applyJigglerSettings(settings);
}

// "10_<min gap s>_<max gap s>_<give-up min>_<style>_<min px>_<max px>_<return 0|1>_<speed>" from the server's
// Settings window. The server sends it whenever the Teensy starts answering, so it's only written to EEPROM when
// something actually changed. Fields after the give-up time may be missing; those keep their current values.
void handleJigglerSettings(const String &msg) {
  const int MAX_FIELDS = 8;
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
    &settings.style, &settings.minPixels, &settings.maxPixels, &settings.returnToStart, &settings.speed };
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
  switch (_jigglerSettings.speed) {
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

  if (_jigglerSettings.style == STYLE_KEY_PRESS) {
    Keyboard.press(KEY_F15);
    delay(random(30, 80));
    Keyboard.release(KEY_F15);
    blinkJiggleLed();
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

  blinkJiggleLed();
}

// Two quick blinks of the yellow LED (which is otherwise steady on while the jiggler is enabled).
void blinkJiggleLed(){
  for (int i = 0; i < 2; i++) {
    digitalWrite(BLUE_LED_PIN, LOW);
    delay(120);
    digitalWrite(BLUE_LED_PIN, HIGH);
    delay(120);
  }

  // The switch interrupt may have turned the jiggler off mid-blink.
  digitalWrite(BLUE_LED_PIN, _jigglerEnabled ? HIGH : LOW);
}

// Lock state bits in keyboard_leds, which the target PC sets to tell its keyboards which lock LEDs to light.
const uint8_t LED_NUM_LOCK = 0x01;
const uint8_t LED_CAPS_LOCK = 0x02;
const uint8_t LED_SCROLL_LOCK = 0x04;
const uint8_t LED_LOCK_MASK = LED_NUM_LOCK | LED_CAPS_LOCK | LED_SCROLL_LOCK;
const unsigned long LOCK_LED_TIMEOUT_MS = 100;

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
  Serial1.print('\n');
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