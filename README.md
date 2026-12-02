# HatorBatteryTray

A small Windows tray app that shows the battery level of a **HATOR wireless mouse** as a number in the notification area. You don't need to keep the official software open.

It also fixes an annoyance with the **Quasar 3 Wireless**. When the PC goes to sleep or shuts down, the mouse keeps its RGB on for the full idle timer. On the cable it flickers dimly for as long as the PC is off. The app turns the lighting off just before sleep or shutdown and puts it back afterwards.

## Supported mice

| Mouse | Connection | USB ID | Battery | Lights off during sleep / shutdown |
|---|---|---|---|---|
| HATOR Quasar 3 Wireless | 2.4 GHz receiver | `379A:0CF0` | yes | yes |
| HATOR Quasar 3 Wireless | USB cable | `379A:0CEF` / `0CEB` | yes (shows charging) | yes |
| HATOR Pulsar 3 Wireless | 2.4 GHz receiver | `379A:3907` | yes | no (not needed / not tested) |

Other HATOR mice built on the same Compx receiver may work if their USB ID is added to the `Models` table in `HatorBatteryTray.cs`.

## Features

- **Battery level in the tray.** The level shows as a coloured number: green above 50%, yellow above 20%, red below that, and blue while charging. A notification appears at 15%.
- **Sleeping mouse.** Wireless mice go into power saving a few seconds after you stop moving them, and the receiver can't read the battery then. In that case the app keeps showing the last value it read. Hovering over the icon triggers a fresh read.
- **Lights off during sleep and shutdown (Quasar 3).** You can turn this on or off from the right-click menu. It is on by default.
  - Before sleep or shutdown, the app saves your lighting (bottom RGB and wheel light) and switches it off.
  - After wake or at the next startup, it restores the lighting as soon as you move the mouse.
  - Lights you turned off yourself in HATOR MouseHUB are never turned back on.
  - Settings you change in MouseHUB are picked up, because the app reads the current lighting each time.
- **Start with Windows.** This option is in the right-click menu.

## Build

You don't need Visual Studio. Windows already includes the .NET Framework 4 C# compiler.

```
build.cmd
```

This produces `HatorBatteryTray.exe`. Copy it anywhere and run it. To regenerate the icon, run `python make_icon.py`. It needs Pillow.

## Files written

All files are written next to the exe:

- `HatorBatteryTray.log`: the sleep, wake and shutdown events, and how long the lights-off took.
- `saved_lighting.bin`: the lighting saved before sleep. It is deleted after a successful restore.

The lights-off setting is stored in `HKCU\Software\HatorBatteryTray` (value `LightsOff`).

## Things to know

- **Flash writes.** The mouse keeps the lighting setting in its own flash memory, the same memory MouseHUB writes to. Each sleep or shutdown cycle causes up to 4 small writes: 2 to switch off and 2 to restore. Nothing is written for lights that are already off. The firmware's wear levelling is unknown. In the worst case (no wear levelling, 10,000 erase cycles), 3 cycles a day would wear the memory out in about 2 years. With the usual nRF52 record-based storage it would take decades. If you are worried, switch the option off from the menu.
- **Sleep timing.** Windows sends `WM_POWERBROADCAST` only as a notice. USB can already be suspending when it arrives, or it can arrive after wake. The app therefore uses `PowerRegisterSuspendResumeNotification`, which runs during the sleep transition. The whole lights-off takes about 0.15 s.
- **Asleep mouse.** If the mouse is already asleep when the PC goes to sleep, it can't be reached. Its lights are already off in that case.
- **Third-party protocol.** This is not affiliated with HATOR. The protocol was worked out by observing the device and the official software, for interoperability. No HATOR files are included.

## Protocol notes

The receiver and the wired mouse expose a vendor HID collection: interface 1, collection 5, usage page `0xFF02`. The app talks to it with 17-byte reports using report ID `0x08`:

```
[08][cmd][00][addr hi][addr lo][len][data ...][checksum]
checksum = 0x55 - sum(bytes 0..15)
```

| cmd | Meaning | Reply |
|---|---|---|
| `0x03` | link status | `data[0]` = 1 when the mouse is awake and linked |
| `0x04` | battery | `data[0]` = percent, `data[1]` = 1 while charging |
| `0x08` | read config memory | `len` bytes from `addr` |
| `0x07` | write config memory | `len` bytes to `addr` |

Quasar 3 config memory:

- **`0xA0`, 7 bytes: bottom RGB.** The bytes are mode, R, G, B, brightness, speed and a checksum, where checksum = `0x55 - sum` of the first 6. Mode `0` means off.
- **`0x4C`: wheel / DPI light.** The bytes are mode and `0x55 - mode`. Mode `0` means off.

## License

MIT, see [LICENSE](LICENSE).
