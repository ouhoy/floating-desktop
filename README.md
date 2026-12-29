# Floating Desktop

A floating dock and a top bar for Windows 11, in place of the normal taskbar.

**Dock:** Start, Task view, your kept apps and everything that is open. Click an app to open it, bring it to the front or minimise it. Right-click it to keep it in the dock, open another window or close it.

**Top bar:** weather, network, volume, battery, date and time. Click the weather to set your city, the icons for quick settings, and the clock for the calendar.

**To quit:** right-click an empty part of the dock and choose "Quit and bring back the taskbar". If the app ever crashes, the normal taskbar comes back by itself.

## Build

Nothing to install: it uses the compiler that comes with Windows 11. Double-click `build.cmd`, then open `FloatingDesktop.exe`.

## Not there yet

- The search pill
- Tray icons of other apps (the ones next to the clock)
- More than one screen: the dock is on the main one, others keep their own taskbar
- Real Wi-Fi strength: it always shows full bars
- Previews of open windows, and number badges on icons
- Starting with Windows

## Good to know

- The weather comes from [open-meteo.com](https://open-meteo.com). It only gets the city you type, and nothing before you type one.
- Settings are two small text files in `%APPDATA%\FloatingDesktop`: `pins.txt` and `city.txt`.
