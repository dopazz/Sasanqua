# Sasanqua

A Windows emulator for the Display Audio head unit of the 2015-16 Honda CR-V. It runs the unit's own Windows CE programs on an emulated SH-4 processor and shows its screen in a window. The mouse is your finger.

"Sasanqua" is the hardware's code name in Honda's update file. It is also a camellia, hence the icon.

![The emulator showing the home screen, with the unit's buttons on the left and the car's controls below](docs/emulator.png)

The debug serial port, here with messages to and from the second processor:

![The debug serial port window](docs/debug-port.png)

This is an independent hobby project, not connected with or endorsed by Honda, Mitsubishi Electric or Apple.

## You need

- 64-bit Windows 10 or 11
- the unit's update file, `SwUpdate.mef`. **It is not included**, because it is Honda's software. Only this version has been tried:
  - version `1.E201.58`, label `H15M DA US 1`, 210,535,935 bytes
  - SHA-256 `626db10246e4899b865fe9cf1151e70e1fc27c24de185a8395b2b25fbd78adc4`

## Build

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then run `build.cmd`. It makes `Sasanqua.exe`, a single file that needs no .NET installation.

## Run

Put the update file in a folder called `firmware` next to the EXE, then start the EXE:

```
Sasanqua.exe
firmware\SwUpdate.mef
```

The home screen appears after about half a minute. The emulator creates two folders beside itself: `emu_data` (the unit's saved settings) and `emu_out` (logs and screenshots).

- The column on the left has the unit's own buttons. Below the screen are the ignition, park/reverse, turn signal, steering, the steering wheel buttons and the LaneWatch button.
- Right-click for the menu: plug in a folder or drive as a USB stick, take a screenshot (or press S), show the debug serial port. You can also drop a folder on the window.
- The buttons `0xF1` to `0xF4` in the debug serial port window send the unit's service codes. `0xF1` opens the service menu.
- USB sticks are read-only, unless you tick "Let the unit write to this stick".
- Closing the window turns the ignition off, so the unit saves its settings first.

Options, for example `Sasanqua.exe notice "usb=D:\Music"`:

| Option | Effect |
|---|---|
| `<folder>` | use the `firmware`, `emu_data` and `emu_out` folders in there |
| `notice` | stop at the safety notice |
| `blank` | forget all saved settings (a copy is kept) |
| `factory` | show the factory self-check on an empty unit; saves nothing |
| `usb=<folder>` | plug in a folder as a USB stick |
| `usbrw=<folder>` | the same, and the unit may write to it |
| `serial` | show the debug serial port |
| `serial=<port>` | also let a terminal program on this PC read it, for example PuTTY (Raw, localhost) |
| `wifi` | pretend that the unit has a Wi-Fi module; there is still no network |

## What works

- **Works:** the menus and settings, volume, music from a USB stick (MP3, AAC, WMA), voice control through the PC's microphone, the backup camera's guide lines, the LaneWatch page, saved settings.
- **Runs for real:** the unit's applications and the program of its second processor (V850).
- **Made up:** the car, the radio stations (they have no sound), the camera pictures and the shape of the guide lines.
- **Missing:** Bluetooth, Wi-Fi and a phone. The Apple CarPlay button is there, but there is no iPhone to connect to.

## Source

- `src/Emulator`: processors, Windows CE calls and stand-ins for the hardware. `Firmware.cs` reads the update file, `Cpu.cs` is the SH-4, `V850.cs` the second processor, `Kernel.cs` and `Api.cs` Windows CE.
- `src/Window`: the window, sound output and microphone.
- `src/make_icon.py`: draws the icon (needs Python and Pillow).

## License

[MIT](LICENSE), © 2026 dopaz. This covers the code in this repository, not the unit's software in `SwUpdate.mef`.

## Credits

[honda-sasanqua-re](https://github.com/dmitriyzov/honda-sasanqua-re) by dmitriyzov documents the software of the same head unit. Its notes helped with the emulation of the second processor and the debug serial port, among other things. Its text is licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Well worth a look if you want to know how the unit works.
