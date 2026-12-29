# Floating Desktop

A floating dock and a top bar for Windows 11, in place of the normal taskbar.

![The top bar](docs/top-bar.png)
![The dock](docs/dock.png)

**Dock:** Start, Task view, the apps pinned to your taskbar and everything that is open. Click an app to open it, bring it to the front or minimise it. Point at it for live previews. Right-click it for the same menu the taskbar has, including pin and unpin.

**Top bar:** weather on the left. On the right: hidden icons, keyboard language, network, volume, battery, date and time. Clicking opens Windows' own panels, and scrolling over the volume icon changes the volume.

**To quit:** right-click an empty part of the dock and choose "Quit and bring back the taskbar". If the app crashes, the normal taskbar comes back by itself.

## How it works

It is a WinUI 3 app with the taskbar's own acrylic. The real taskbar keeps running, but invisible. The app reads your pins, status icons and weather from it, so they always match Windows. Start, quick settings, notifications, the calendar and the right-click menus are the real ones, moved next to the dock and the top bar.

| File | What it does |
| --- | --- |
| `Bar.cs` | The windows themselves: no frame, never take the focus, keep their strip of the screen clear |
| `Dock.cs`, `TopBar.cs`, `Preview.cs` | What you see |
| `Taskbar.cs`, `Apps.cs` | Reading the real taskbar, the open windows and the app icons |
| `Panels.cs` | Moving Windows' own panels into place |
| `Weather.cs` | The weather picture |

## Build

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). On an ARM PC, write `ARM64` instead of `x64`.

```
dotnet build -c Release -p:Platform=x64 -o out
out\FloatingDesktop.exe
```

`out\FloatingDesktop.exe --check` tests the parts that can be tested without a screen, and writes the result to `%LOCALAPPDATA%\FloatingDesktop\check.txt`.

## Not there yet

- The search pill
- More than one screen: the dock is on the main one
- Dragging icons to reorder them, and number badges on icons
- Starting with Windows

## Good to know

- Tried on one Windows 11 PC (ARM, version 26H2, 200 % scale, English). It relies on how the taskbar is built inside, so a Windows update can break parts of it.
- Start's right-click menu can flash in its old place for one frame as it opens.
- The weather is the one Windows shows in the taskbar. The app only downloads its picture, from Microsoft's server `assets.msn.com`, and keeps a copy.
