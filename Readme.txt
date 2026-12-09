FluffyKVM
=========

Use the keyboard and mouse of one PC (the "server") to control a second PC (the "target").

The recommended setup uses a Teensy 4.1 that acts as a real USB keyboard and mouse on the
target, so the target needs no software and it works at the login screen, the lock screen,
in the BIOS, and on non-Windows machines.


How it works
------------

  Server PC                                                     Target PC
  FluffyKVMServer --USB--> FT232RL --TX/RX--> Teensy 4.1 --USB--> (sees a keyboard + mouse)

1. FluffyKVMServer captures the server's keyboard and mouse and sends text commands to the
   FT232RL's COM port at 115200 baud.
2. The FT232RL is wired to the Teensy's Serial1 (pins 0/1).
3. The Teensy turns each command into USB keyboard/mouse input on the target.

FluffyKVMClient is NOT needed for this setup. The Teensy replaces it.


Hardware
--------

- Teensy 4.1
- FT232RL USB-to-serial adapter, set to 3.3V logic (Teensy 4.1 pins are NOT 5V tolerant;
  many FT232RL boards have a 3.3V/5V jumper)
- Optional: three LEDs and a toggle switch (see "LEDs and jiggler")

USB cables:
- FT232RL  --> server PC
- Teensy   --> target PC
If these are swapped, FluffyKVMServer says so and won't start.

Wiring between FT232RL and Teensy:

  FT232RL      Teensy 4.1        Wire
  -------      ----------        ----
  GND          GND               black
  TX           RX1 (pin 0)       red
  RX           TX1 (pin 1)       brown   (not currently used; the Teensy doesn't reply)

Don't connect the FT232RL's VCC to the Teensy. Each board is powered by its own USB cable.


Flashing the Teensy
-------------------

1. Open TeensyKVM/TeensyKVM.ino in the Arduino IDE with Teensyduino installed.
2. Tools > Board > Teensy 4.1
3. Tools > USB Type > "Serial + Keyboard + Mouse + Joystick"   (required)
4. Plug the Teensy into the PC running the IDE and upload.
5. Move the Teensy back to the target PC.

The server and firmware must match. After pulling changes that touch TeensyKVM.ino, reflash.

Command-line build (the Arduino IDE bundles arduino-cli):
  "C:\Program Files\Arduino IDE\resources\app\lib\backend\resources\arduino-cli.exe" ^
      compile -b teensy:avr:teensy41:usb=serialhid TeensyKVM


Using FluffyKVMServer
---------------------

Build FluffyKVM.sln in Visual Studio and run FluffyKVMServer.

1. Choose "Teensy" mode (the default). The FT232RL is found automatically by its USB ID and
   the baud rate is fixed at 115200. Click Refresh after plugging things in.
2. Check the status line:
     Ready (FT232RL on COMx)           good to go
     FT232RL not detected              plug the FT232RL into the server PC
     USB cables are swapped / Teensy   the Teensy is plugged into the server PC; move it to
       is plugged into this PC         the target (Start is blocked so it can't type back
                                       into the server)
3. Click Start. The server's keyboard and mouse now control the target.

While running:
- Right Ctrl pauses/resumes sending. While paused, the server's keyboard and mouse work
  normally on the server. Right Ctrl itself is never sent to the target.
- Send Ctrl+Alt+Delete: Windows won't let the app capture Ctrl+Alt+Delete, so use this
  button instead. Pause with Right Ctrl, click it, and sending resumes with Ctrl+Alt+Delete
  pressed on the target.
- Send Clipboard: pause with Right Ctrl, click it, and the clipboard text is typed on the
  target (about 60 characters a second) and sending resumes. Press Right Ctrl to stop early.
  Characters that aren't on a US keyboard (emoji, accented letters) are skipped, and the
  target should use a US keyboard layout.
- Caps/Num/Scroll Lock on the target are kept in sync with the server.
- If the FT232RL is unplugged, capture stops and a "Disconnected" message appears.
- When capture pauses or stops, the Teensy releases any held keys and mouse buttons. If the
  server goes silent for 3 seconds (unplugged, crashed), the Teensy releases them too.
  Sleep on the target doesn't cause errors on the server.


LEDs and jiggler (optional)
---------------------------

  Pin 2   red LED      not sending (paused or stopped)
  Pin 3   green LED    sending
  Pin 4   yellow LED   off: jiggler disabled
                       steady: jiggler enabled (blinks twice after each jiggle)
                       flashing: enabled but gave up after 1 hour without input
  Pin 5   switch       to GND enables the jiggler (internal pull-up)

The jiggler keeps the target awake through short breaks so it doesn't lock. When there's been
no real input, it moves the pointer a few pixels and back at random gaps of 1.5-4.5 minutes.
After an hour without real input it stops, so the target still locks if you've actually left.
The hour restarts with any real input or when the switch is turned on. It runs on the Teensy
alone, whether or not the server is running. Timings are constants at the top of TeensyKVM.ino.


Troubleshooting
---------------

- Windows shows "Unknown USB Device (Device Descriptor Request Failed)" when the FT232RL is
  plugged in: usually a charge-only USB cable. Try a known data cable, a port on the back of
  the PC, and the FT232RL on its own with the Teensy wires disconnected. If it still fails,
  the board (or a counterfeit FTDI chip) is bad.
- Keys appear on the target as garbage: the baud rate doesn't match. Teensy mode always uses
  115200, matching the firmware.
- Green LED stays on and the jiggler never runs: the Teensy has old firmware. Reflash.
- Keys missing on the target: the virtual-key code isn't in vkToHid() in TeensyKVM.ino.


Other modes (legacy)
--------------------

Before the Teensy, FluffyKVMServer sent messages to FluffyKVMClient running on the target,
which simulated the input in software (no lock screen, no Ctrl+Alt+Delete):
- USB: a USB null-modem serial cable between the PCs. The one used here needs the Prolific
  PL2303 driver.
- TCP / UDP / pCap: over the network. (TCP is likely broken: TcpBroadcaster disposes its
  stream after each send.)
