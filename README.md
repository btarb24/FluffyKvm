# FluffyKVM

Use the keyboard and mouse of one PC (the "server") to control a second PC (the "target").

The recommended setup uses a Teensy 4.1 that acts as a real USB keyboard and mouse on the target, so the target needs no software and it works at the login screen, the lock screen, in the BIOS, and on non-Windows machines.

## How it works

```
Server PC                                                       Target PC
FluffyKVMServer --USB--> FT232RL --TX/RX--> Teensy 4.1 --USB--> (sees a keyboard + mouse)
```

1. FluffyKVMServer captures the server's keyboard and mouse and sends text commands to the FT232RL's COM port at 1,000,000 baud.
2. The FT232RL is wired to the Teensy's Serial1 (pins 0/1).
3. The Teensy turns each command into USB keyboard/mouse input on the target.

FluffyKVMClient is **not** needed for this setup. The Teensy replaces it.

## Hardware

- Teensy 4.1
- FT232RL USB-to-serial adapter, set to **3.3V logic**. Teensy 4.1 pins are not 5V tolerant, and many FT232RL boards have a 3.3V/5V jumper.
- Optional: red, yellow and green LEDs, and a toggle switch with a blue ring LED (see [LEDs and jiggler](#leds-and-jiggler-optional)).

USB cables:

- FT232RL → server PC
- Teensy → target PC

If these are swapped, FluffyKVMServer says so and won't connect.

Wiring between FT232RL and Teensy:

| FT232RL | Teensy 4.1  | Wire  | Notes |
|---------|-------------|-------|-------|
| GND     | GND         | black |       |
| TX      | RX1 (pin 0) | red   |       |
| RX      | TX1 (pin 1) | brown | The Teensy's replies, shown as the Destination status. Optional: without it everything works except that status. |

Don't connect the FT232RL's VCC to the Teensy. Each board is powered by its own USB cable.

## Flashing the Teensy

1. Open `TeensyKVM/TeensyKVM.ino` in the Arduino IDE with Teensyduino installed.
2. **Tools → Board → Teensy 4.1**
3. **Tools → USB Type → Serial + Keyboard + Mouse + Joystick** (required)
4. Plug the Teensy into the PC running the IDE and upload.
5. Move the Teensy back to the target PC.

The server and firmware must match. After pulling changes that touch `TeensyKVM.ino`, reflash.

Command-line build (the Arduino IDE bundles arduino-cli):

```
"C:\Program Files\Arduino IDE\resources\app\lib\backend\resources\arduino-cli.exe" compile -b teensy:avr:teensy41:usb=serialhid TeensyKVM
```

## Using FluffyKVMServer

Build `FluffyKVM.sln` in Visual Studio and run FluffyKVMServer.

1. Choose **Fluffy Box** mode (the default). The FT232RL is found automatically by its USB ID and the baud rate is fixed at 1,000,000 (so it isn't shown). The status updates on its own when you plug in or unplug the FT232RL or the Teensy.
2. Check the **Hardware** section:

   | Row | Status | Meaning |
   |-----|--------|---------|
   | Source | Ready (FT232RL on COMx) | Good to go |
   | Source | FT232RL not detected | Plug the FT232RL into the server PC |
   | Source | FT232RL on COMx, but it couldn't be opened | Another program has the port open. Close it; the server retries every second. |
   | Destination | Teensy responding; the target PC is awake | Good to go |
   | Destination | Teensy responding; the target PC is asleep | The target PC has suspended its USB port |
   | Destination | Teensy responding, but no PC is using it as a keyboard | The Teensy has power but isn't set up by a PC, e.g. it's on a charger |
   | Destination | No reply from the Teensy | The target PC is off or has cut USB power, the Teensy is unplugged, the brown wire is loose, or the Teensy needs reflashing |
   | Destination | The Teensy is plugged into this PC | Move the Teensy to the target. Connect is blocked so it can't type back into the server. |

   The Destination status is information only. A missing reply never disconnects you. In Fluffy Box mode the server keeps the FT232RL's port open whenever it's plugged in, so the Teensy is checked before you connect too, and no other program can use the FT232RL while the server is running.

3. Click **Connect**. The server's keyboard and mouse now control the target. **Disconnect** stops.

The state shows as a coloured dot in the window and as a paw print icon in the system tray and taskbar:

| Colour | State |
|--------|-------|
| Green  | Sending: the server's keyboard and mouse control the target |
| Yellow | Paused: connected, but input stays on the server (press Right Ctrl to send) |
| Red    | Disconnected |

Double-click the tray icon to bring the window back; right-click it to exit.

While connected:

- **Right Ctrl** pauses/resumes sending. While paused, the server's keyboard and mouse work normally on the server. Right Ctrl itself is never sent to the target.
- **Send Ctrl+Alt+Delete**: Windows won't let the app capture Ctrl+Alt+Delete, so use this button instead. Pause with Right Ctrl, click it, and sending resumes with Ctrl+Alt+Delete pressed on the target.
- **Send Clipboard**: pause with Right Ctrl, click it, and the clipboard text is typed on the target (about 60 characters a second) and sending resumes. Press Right Ctrl to stop early. Characters that aren't on a US keyboard (emoji, accented letters) are skipped, and the target should use a US keyboard layout.
- **Auto connect** (Settings): connects in Fluffy Box mode when the server starts or the FT232RL is plugged in. It connects paused unless **Enter send mode after auto connecting** is on. After you click Disconnect, it won't reconnect until the FT232RL is unplugged and plugged back in, or the server restarts.
- Caps/Num/Scroll Lock on the target are kept in sync with the server.
- If the FT232RL is unplugged, the server disconnects and a "Disconnected" message appears.
- When sending pauses or you disconnect, the Teensy releases any held keys and mouse buttons. If the server goes silent for 3 seconds (unplugged, crashed), the Teensy releases them too. Sleep on the target doesn't cause errors on the server.

## LEDs and jiggler (optional)

| Pin | Part       | Meaning |
|-----|------------|---------|
| 2 + FT232RL DTR | Red LED | Not connected (see below) |
| 3   | Green LED  | Connected and sending |
| 4   | Yellow LED | Connected and paused (Right Ctrl) |
| 5   | Switch     | To GND enables the jiggler (internal pull-up) |
| 6   | Blue ring LED on the switch | Off: jiggler disabled<br>Steady: jiggler enabled (blinks twice after each jiggle)<br>Flashing: enabled but gave up after the give-up time (1 hour by default) without input |

Exactly one of red, yellow and green is lit at a time. The server sends its state whenever it changes and repeats it in every heartbeat, so the LEDs catch up within a second if the Teensy restarts or misses a message. If the server goes quiet for 3 seconds, the Teensy switches to red.

The red LED is shared by both boards, so it lights when either one has power, even if the other has none:

```
FT232RL DTR ──▶|──┐
                  ├── red LED (long leg) ── 220 Ω ── GND
Teensy pin 2 ─▶|──┘
```

- The diodes (1N5817 or any diode reading under about 0.75 V forward and open in reverse) stop each board feeding current into the other when that one is unpowered. Their stripes join at the LED.
- Use 330 Ω with Schottky diodes for about 3 mA, or 220 Ω for a little brighter. The resistor can go on either side of the LED.
- Use the FT232RL's plain DTR pin, not one that goes through a capacitor (some boards add one for Arduino auto-reset).

Who lights it:

| Situation | Red lit by |
|-----------|------------|
| Server not running, not connected, or no reply from the Teensy | FT232RL (DTR sits high unless the server pulls it low) |
| Teensy powered, FT232RL unpowered (server PC off) | Teensy (pin 2 is high whenever it isn't connected) |
| Not connected, both powered | Both (same LED) |
| Connected (sending or paused) | Nobody: green or yellow is on instead |

Green and yellow each go straight from their pin through a resistor (120–330 Ω, chosen by eye) to GND, staying under about 8 mA per pin.

The blue ring is rated 12–24 V with a built-in resistor, so it's too dim on a 3.3 V pin. Pin 6 switches it on 5 V through a 2N3904 transistor instead:

```
Teensy VIN (5 V) ── ring + ── ring − ── C
Teensy pin 6 ── 1 kΩ ──────────────── B   2N3904 (flat face toward you: E B C)
Teensy GND ────────────────────────── E
```

No firmware change is needed; pin 6 is still driven high for on.

The jiggler keeps the target awake through short breaks so it doesn't lock. When there's been no real input, it moves the pointer a few pixels and back at random gaps of 1.5–4.5 minutes. After an hour without real input it stops, so the target still locks if you've actually left. The hour restarts with any real input or when the switch is turned on. It runs on the Teensy alone, whether or not the server is running.

To change how often it jiggles, how long until it deactivates, and how each jiggle moves, click the **Settings** link in the top right of the server window. Each jiggle can **Glide** (one pixel at a time, at a slow, normal or fast speed, or mixed, which picks one of those at random for each jiggle, or for each move in a full simulation), **Jump** (the whole distance at once), be a **Key press** that taps F15, a key nothing uses, without moving the pointer, or be a **Full simulation**: 3 to 7 long, curved moves around the area of the screen the pointer is in, with a hand's slow-fast-slow speed, the odd overshoot and correction, and pauses from none to a few seconds between them. A full simulation ignores the distance and return settings (it leaves the pointer at its last spot), uses the speed setting, and stops the moment you touch the mouse or keyboard (or turn the switch off). For Glide and Jump you can also set the distance (1–50 pixels, picked at random between the two numbers) and whether the pointer returns to where it started. **Press F15 after jiggle** also taps F15 after each mouse jiggle, for programs that only watch the keyboard. The defaults are a 2–5 pixel glide at normal speed that returns. The server sends them to the Teensy within a second, and again whenever the Teensy starts answering (e.g. the target PC powers on). The Teensy saves them in its EEPROM, so they stay after a restart and apply without the server running. The defaults are at the top of `TeensyKVM.ino`.

To watch what a jiggle looks like, open **Debug** from the server's tray menu and click **Jiggle Now**. It does one jiggle with the current settings right away, even with the switch off. The Debug window also shows what the Fluffy Box reports about its jiggler: the switch, whether it's waiting, jiggling or has given up, the seconds until the next jiggle and until it gives up, the last jiggle, and the settings it's actually using. The main window shows the switch as a **Jiggler** line under Hardware while the Fluffy Box is answering.

## Troubleshooting

- **Windows shows "Unknown USB Device (Device Descriptor Request Failed)" when the FT232RL is plugged in.** Usually a charge-only USB cable. Try a known data cable, a port on the back of the PC, and the FT232RL on its own with the Teensy wires disconnected. If it still fails, the board (or a counterfeit FTDI chip) is bad.
- **Keys appear on the target as garbage.** The baud rate doesn't match. Fluffy Box mode always uses 1,000,000, matching the firmware; a Teensy still on older firmware (115200) needs reflashing. To change the speed, change `TeensyBaudRate` in the server's `App.xaml.cs` and `SERIAL1_BAUD_RATE` in `TeensyKVM.ino` together (the FT232RL tops out at 3,000,000).
- **The LEDs don't match the server's state, or the blue ring never lights.** The Teensy has old firmware. Reflash.
- **Keys missing on the target.** The virtual-key code isn't in `vkToHid()` in `TeensyKVM.ino`.

## Other modes (legacy)

Before the Teensy, FluffyKVMServer sent messages to FluffyKVMClient running on the target, which simulated the input in software (no lock screen, no Ctrl+Alt+Delete):

- **USB**: a USB null-modem serial cable between the PCs. The one used here needs the Prolific PL2303 driver.
- **TCP / UDP / pCap**: over the network. TCP is likely broken: `TcpBroadcaster` disposes its stream after each send.
