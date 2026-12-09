#define ENABLE_DEBUG_MODE false

#include "hardware/uart.h"
#include "hardware/gpio.h"
#include "ws2812.pio.h"
#include "hardware/pio.h"

#if !ENABLE_DEBUG_MODE
  #include "Keyboard.h"
  #include "Mouse.h"
#endif

#define MOUSE_BACK 8
#define MOUSE_FORWARD 16

struct KeyInfo {
  uint8_t code;     // ASCII or HID keycode
  bool shift;       // true if Shift should be pressed
};
struct MouseQueueItem {
    int dx;
    int dy;
    int wheel; // optional, default 0
};
boolean _jigglerEnabled;
unsigned long _lastJiggle;
const unsigned long _jiggleInterval = 4UL * 60UL * 1000UL; // 4 minutes in milliseconds
const int UART_TX_PIN = 0;
const int UART_RX_PIN = 1;
const uint8_t RED_LED_PIN = 2;
const uint8_t GREEN_LED_PIN = 3;
const uint8_t YELLOW_LED_PIN = 6;
const uint8_t SWITCH_PIN = 5;
const uint8_t BUILTIN_RGB_LED = 16; //WS2812
const uint8_t RGB_STATE_MACHINE = 0;
const PIO RGB_PIO = pio0;

// HID input buffer
String _inputBuffer;
const int MOUSE_QUEUE_SIZE = 16;
MouseQueueItem mouseQueue[MOUSE_QUEUE_SIZE];
int queueHead = 0;
int queueTail = 0;

//////////////////////////////////////////////////
// Teensy Relay Logic
//////////////////////////////////////////////////
void setup() {
  #if (ENABLE_DEBUG_MODE) //there's only one USB port, so need to turn off the HID reporting to use Serial Monitor for debugging
    Serial.begin(115200); // Debug
  #else
    Keyboard.begin();
    Mouse.begin();
  #endif

  uart_init(uart0, 115200);
  gpio_set_function(UART_TX_PIN, GPIO_FUNC_UART);
  gpio_set_function(UART_RX_PIN, GPIO_FUNC_UART);
  log("UART0 ready");

  // Initialize PIO for WS2812
  uint offset = pio_add_program(RGB_PIO, &ws2812_program);
  ws2812_program_init(RGB_PIO, RGB_STATE_MACHINE, offset, BUILTIN_RGB_LED, 800000, false);
  
  pinMode(RED_LED_PIN, OUTPUT); //red
  pinMode(GREEN_LED_PIN, OUTPUT); //green
  pinMode(YELLOW_LED_PIN, OUTPUT); //yellow
  gpio_disable_pulls(YELLOW_LED_PIN); 
  pinMode(SWITCH_PIN, INPUT_PULLUP); //switch
  
  attachInterrupt(digitalPinToInterrupt(SWITCH_PIN), evaluateJigglerSwitch, CHANGE);

  evaluateJigglerSwitch();
  setInactive();
}

void loop() {  
  unsigned long now = millis();
  bool messageProcessed = false;

  while (uart_is_readable(uart0)) {
    messageProcessed = true;
    
    setRGBColor(0x00FF0000); //red

    char c = uart_getc(uart0);
    if (c == '\n') {
      setActive();
      processMessage(_inputBuffer);
      _lastJiggle = now;
      _inputBuffer = "";
    } else {
      _inputBuffer += c;
    }
  }

  while (!isQueueEmpty()) {
    MouseQueueItem item = dequeueMouse();
    Mouse.move(item.dx, item.dy, item.wheel);
  }

  if (!messageProcessed) {    
    setRGBColor(0x00000000); // off
  }

  if (_jigglerEnabled && now - _lastJiggle >= _jiggleInterval) {
    _lastJiggle = now;
    jiggle();
  }
}

bool isQueueEmpty() {
  return queueHead == queueTail;
}

bool isQueueFull() {
  return ((queueHead + 1) % MOUSE_QUEUE_SIZE) == queueTail;
}

void enqueueMouse(int dx, int dy, int wheel = 0) {
  if (!isQueueFull()) {
    mouseQueue[queueHead] = {dx, dy, wheel};
    queueHead = (queueHead + 1) % MOUSE_QUEUE_SIZE;
  }
}

MouseQueueItem dequeueMouse() {
  MouseQueueItem item = {0, 0, 0};
  if (!isQueueEmpty()) {
    item = mouseQueue[queueTail];
    queueTail = (queueTail + 1) % MOUSE_QUEUE_SIZE;
  }
  return item;
}

void setRGBColor(uint32_t color){
  #if (ENABLE_DEBUG_MODE)
    pio_sm_put_blocking(RGB_PIO, RGB_STATE_MACHINE, color << 8); 
  #endif
}

void evaluateJigglerSwitch(){
  if (digitalRead(SWITCH_PIN) == HIGH)
    disableJiggler();
  else
    enableJiggler();
}

void enableJiggler(){
  _jigglerEnabled = true;
  digitalWrite(YELLOW_LED_PIN, HIGH);
 // log("jiggler enabled");
}

void disableJiggler(){
  _jigglerEnabled = false;
  digitalWrite(YELLOW_LED_PIN, LOW); 
 // log("jiggler disabled");
}

void jiggle(){
  log("jiggle");

  int dx = random(-1, 2); // -1, 0, 1
  int dy = random(-1, 2); // -1, 0, 1

  if (dx == 0 && dy == 0) {
    dx = 1; // ensure at least some movement
  }

  #if !ENABLE_DEBUG_MODE
    enqueueMouse(dx, dy);
  #else
    log(String("mouse move: dx=") + dx + ", dy=" + dy);
  #endif
}

// Helper to ensure the target lock key matches the desired state
void setLockKey(bool desired, uint8_t key) {
  log(String("setLockKey: desired=") + desired + ", key=" + key);
  // Press and release the key once to toggle
  #if !ENABLE_DEBUG_MODE
    Keyboard.press(key);
    Keyboard.release(key);

    // If desired state is OFF, press/release again to turn it off
    if (!desired) {
      Keyboard.press(key);
      Keyboard.release(key);
    }
  #endif
}

void processMessage(String msg) {
  int firstSep = msg.indexOf('_');
  if (firstSep == -1) return;

  int type = msg.substring(0, firstSep).toInt();
  String data = msg.substring(firstSep + 1);

  switch (type) {
    case 0: { // KeyDown
      break;
    }

    case 1: { // KeyUp
      break;
    }

    case 2: { // MouseMove dx_dy
      int sep = data.indexOf('_');
      if (sep == -1)
        return;

      int dx = data.substring(0, sep).toInt();
      int dy = data.substring(sep + 1).toInt();
      enqueueMouse(dx, dy); // smooth queue
      break;
    }

    case 3: { // MouseDown

      break;
    }

    case 4: { // MouseUp
      break;
    }

    case 5: { // MouseWheel
      break;
    }

    case 6: { // LockKeySync
      break;
    }

    case 7: { // active state
      break;
    }
  }
}

void setActive(){
  log("Server active");
  digitalWrite(RED_LED_PIN, LOW); 
  digitalWrite(GREEN_LED_PIN, HIGH); 
}

void setInactive(){
  log("Server inactive");
  digitalWrite(RED_LED_PIN, HIGH);
  digitalWrite(GREEN_LED_PIN, LOW); 
}

void log(const String&  logMsg) {
  #if (ENABLE_DEBUG_MODE)
    Serial.println(logMsg);
  #endif
}

KeyInfo vkToKeyInfo(int vk) {
  // --- Printable letters ---
  if (vk >= 0x41 && vk <= 0x5A) {   // A-Z
    return { uint8_t(vk - 0x41 + 0x04), true };  // HID codes 0x04..0x1D, shift required
  }

  // --- Numbers ---
  if (vk >= 0x30 && vk <= 0x39) {   // 0-9
    return { uint8_t(vk - 0x30 + 0x27), false }; // HID 0x27..0x26 (check mapping)
  }

  switch (vk) {
    // Space / control keys
    case 0x20: return { 0x2C, false };  // Space
    case 0x0D: return { 0x28, false };  // Enter
    case 0x08: return { 0x2A, false };  // Backspace
    case 0x09: return { 0x2B, false };  // Tab
    case 0x1B: return { 0x29, false };  // Escape

    // --- Symbols with optional shift ---
    case 0xBA: return { 0x33, false };  // ; :
    case 0xBB: return { 0x2E, false };  // = +
    case 0xBC: return { 0x36, false };  // , <
    case 0xBD: return { 0x2D, false };  // - _
    case 0xBE: return { 0x37, false };  // . >
    case 0xBF: return { 0x38, false };  // / ?
    case 0xC0: return { 0x35, false };  // ` ~
    case 0xDB: return { 0x2F, false };  // [ {
    case 0xDC: return { 0x31, false };  // \ |
    case 0xDD: return { 0x30, false };  // ] }
    case 0xDE: return { 0x34, false };  // ' "

    // --- Arrow keys ---
    case 0x25: return { 0x50, false };  // Left
    case 0x26: return { 0x52, false };  // Up
    case 0x27: return { 0x4F, false };  // Right
    case 0x28: return { 0x51, false };  // Down

    // --- Function keys ---
    case 0x70: return { 0x3A, false }; // F1
    case 0x71: return { 0x3B, false }; // F2
    case 0x72: return { 0x3C, false }; // F3
    case 0x73: return { 0x3D, false }; // F4
    case 0x74: return { 0x3E, false }; // F5
    case 0x75: return { 0x3F, false }; // F6
    case 0x76: return { 0x40, false }; // F7
    case 0x77: return { 0x41, false }; // F8
    case 0x78: return { 0x42, false }; // F9
    case 0x79: return { 0x43, false }; // F10
    case 0x7A: return { 0x44, false }; // F11
    case 0x7B: return { 0x45, false }; // F12

    // --- Modifiers ---
    case 0xA0: return { 0xE1, false }; // Left Shift
    case 0xA1: return { 0xE5, false }; // Right Shift
    case 0xA2: return { 0xE0, false }; // Left Ctrl
    case 0xA3: return { 0xE4, false }; // Right Ctrl
    case 0xA4: return { 0xE2, false }; // Left Alt
    case 0xA5: return { 0xE6, false }; // Right Alt
    case 0x5B: return { 0xE3, false }; // Left GUI (Win)
    case 0x5C: return { 0xE7, false }; // Right GUI (Win)

    // --- Numpad keys ---
    case 0x60: return { 0x62, false }; // NumPad 0
    case 0x61: return { 0x59, false }; // NumPad 1
    case 0x62: return { 0x5A, false }; // NumPad 2
    case 0x63: return { 0x5B, false }; // NumPad 3
    case 0x64: return { 0x5C, false }; // NumPad 4
    case 0x65: return { 0x5D, false }; // NumPad 5
    case 0x66: return { 0x5E, false }; // NumPad 6
    case 0x67: return { 0x5F, false }; // NumPad 7
    case 0x68: return { 0x60, false }; // NumPad 8
    case 0x69: return { 0x61, false }; // NumPad 9
    case 0x6A: return { 0x55, false }; // Multiply
    case 0x6B: return { 0x57, false }; // Add
    case 0x6D: return { 0x56, false }; // Subtract
    case 0x6E: return { 0x63, false }; // Decimal
    case 0x6F: return { 0x54, false }; // Divide

    // --- Multimedia keys (if needed, adjust as HID consumer codes) ---
    case 0xAD: return { 0x7F, false }; // Volume Mute
    case 0xAE: return { 0x81, false }; // Volume Down
    case 0xAF: return { 0x80, false }; // Volume Up
    case 0xB0: return { 0xB5, false }; // Next Track
    case 0xB1: return { 0xB6, false }; // Previous Track
    case 0xB2: return { 0xB7, false }; // Stop
    case 0xB3: return { 0xCD, false }; // Play/Pause
    case 0xB4: return { 0x8A, false }; // Mail
    case 0xB5: return { 0xB8, false }; // Media

    default: return { 0, false };      // unmapped
  }
}

int vkToHid(int vk) {
  switch (vk) {
    // Letters
    case 0x41: return 0x04; // A
    case 0x42: return 0x05; // B
    case 0x43: return 0x06; // C
    case 0x44: return 0x07; // D
    case 0x45: return 0x08; // E
    case 0x46: return 0x09; // F
    case 0x47: return 0x0A; // G
    case 0x48: return 0x0B; // H
    case 0x49: return 0x0C; // I
    case 0x4A: return 0x0D; // J
    case 0x4B: return 0x0E; // K
    case 0x4C: return 0x0F; // L
    case 0x4D: return 0x10; // M
    case 0x4E: return 0x11; // N
    case 0x4F: return 0x12; // O
    case 0x50: return 0x13; // P
    case 0x51: return 0x14; // Q
    case 0x52: return 0x15; // R
    case 0x53: return 0x16; // S
    case 0x54: return 0x17; // T
    case 0x55: return 0x18; // U
    case 0x56: return 0x19; // V
    case 0x57: return 0x1A; // W
    case 0x58: return 0x1B; // X
    case 0x59: return 0x1C; // Y
    case 0x5A: return 0x1D; // Z

    // Numbers
    case 0x30: return 0x27; // 0
    case 0x31: return 0x1E; // 1
    case 0x32: return 0x1F; // 2
    case 0x33: return 0x20; // 3
    case 0x34: return 0x21; // 4
    case 0x35: return 0x22; // 5
    case 0x36: return 0x23; // 6
    case 0x37: return 0x24; // 7
    case 0x38: return 0x25; // 8
    case 0x39: return 0x26; // 9

    // Numpad
    case 0x60: return 0x62; // NumPad 0
    case 0x61: return 0x59; // NumPad 1
    case 0x62: return 0x5A; // NumPad 2
    case 0x63: return 0x5B; // NumPad 3
    case 0x64: return 0x5C; // NumPad 4
    case 0x65: return 0x5D; // NumPad 5
    case 0x66: return 0x5E; // NumPad 6
    case 0x67: return 0x5F; // NumPad 7
    case 0x68: return 0x60; // NumPad 8
    case 0x69: return 0x61; // NumPad 9
    case 0x6A: return 0x57; // Multiply
    case 0x6B: return 0x55; // Add
    case 0x6C: return 0x56; // Separator
    case 0x6D: return 0x56; // Subtract
    case 0x6E: return 0x63; // Decimal
    case 0x6F: return 0x54; // Divide

    // Controls
    case 0x08: return 0x2A; // Backspace
    case 0x09: return 0x2B; // Tab
    case 0x0D: return 0x28; // Enter
    case 0x10: return 0xE1; // Shift
    case 0x11: return 0xE0; // Control
    case 0x12: return 0xE2; // Alt
    case 0x1B: return 0x29; // Escape
    case 0x20: return 0x2C; // Space
    case 0x2D: return 0x49; // Insert
    case 0x2E: return 0x4C; // Delete
    case 0x21: return 0x4B; // PageUp
    case 0x22: return 0x4E; // PageDown
    case 0x23: return 0x4D; // End
    case 0x24: return 0x4A; // Home
    case 0x25: return 0x50; // Left Arrow
    case 0x26: return 0x52; // Up Arrow
    case 0x27: return 0x4F; // Right Arrow
    case 0x28: return 0x51; // Down Arrow
    case 0x2C: return 0x46; // PrintScreen
    case 0x14: return 0x39; // CapsLock

    // Function keys
    case 0x70: return 0x3A; // F1
    case 0x71: return 0x3B; // F2
    case 0x72: return 0x3C; // F3
    case 0x73: return 0x3D; // F4
    case 0x74: return 0x3E; // F5
    case 0x75: return 0x3F; // F6
    case 0x76: return 0x40; // F7
    case 0x77: return 0x41; // F8
    case 0x78: return 0x42; // F9
    case 0x79: return 0x43; // F10
    case 0x7A: return 0x44; // F11
    case 0x7B: return 0x45; // F12

    // OEM keys
    case 0xBA: return 0x33; // Semicolon / Colon
    case 0xBB: return 0x2E; // Plus / Equals
    case 0xBC: return 0x36; // Comma / Less
    case 0xBD: return 0x2D; // Minus / Underscore
    case 0xBE: return 0x37; // Period / Greater
    case 0xBF: return 0x38; // Slash / Question
    case 0xC0: return 0x35; // Tilde / Backtick
    case 0xDB: return 0x2F; // Left Bracket / Brace
    case 0xDC: return 0x31; // Backslash / Pipe
    case 0xDD: return 0x30; // Right Bracket / Brace
    case 0xDE: return 0x34; // Quote / Double Quote

    // Modifiers    
    case 0xA0: return 0xE1; // Left Shift
    case 0xA1: return 0xE5; // Right Shift
    case 0xA2: return 0xE0; // Left Ctrl
    case 0xA4: return 0xE2; // Left Alt
    case 0xA5: return 0xE6; // Right Alt
    case 0x5B: return 0xE3; // Windows / GUI

    // Multimedia keys (Consumer HID)
    case 0xAD: return 0x7F; // Volume Mute
    case 0xAE: return 0x81; // Volume Down
    case 0xAF: return 0x80; // Volume Up
    case 0xB0: return 0xB5; // Next Track
    case 0xB1: return 0xB6; // Previous Track
    case 0xB2: return 0xB7; // Stop
    case 0xB3: return 0xCD; // Play/Pause
    case 0xB4: return 0x8A; // Mail
    case 0xB5: return 0xB8; // Media

    default: return 0; //unmapped
  }
}