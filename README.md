<img src="design/logo.png" alt="" width="112">

# Floating Desktop

A floating dock and a top bar for Windows 11, in place of the normal taskbar.

![The top bar](docs/top-bar.png)
![The dock](docs/dock.png)

## Download

From the [latest release](https://github.com/ouhoy/floating-desktop/releases/latest):

- **`FloatingDesktop-x64.exe`** for most PCs (Intel or AMD)
- **`FloatingDesktop-arm64.exe`** for ARM PCs (Snapdragon, or Windows on a Mac with Apple silicon)

It is one file with everything in it, and there is nothing to install: put it where you want to keep it and open it. The first start takes a few seconds longer, because the app unpacks itself into your temp folder (about 170 MB).

The file is not signed, so Windows may show "Windows protected your PC". Choose "More info", then "Run anyway".

You need Windows 11, version 22H2 or newer.

## What it does

**Dock:** Start, Task view, the apps pinned to your taskbar and everything that is open. Click an app to open it, bring it to the front or minimise it. Point at it for live previews. Right-click it for the same menu the taskbar has, including pin and unpin. The dock is only as wide as its icons: it grows when you open an app and shrinks when you close one. Drag an icon to give it another place. Hold a file over an app to bring its window to the front.

**Top bar:** weather on the left. On the right: the icons of your apps, keyboard language, network, volume, battery, date and time. There is no arrow with hidden icons: they are all in the bar, and clicking or right-clicking one does what it does on the taskbar. If an app has a small panel for its icon, the panel opens right under the icon, even when the app itself only knows the bottom corner of the screen. Clicking the rest opens Windows' own panels, which drop down from the bar. Scrolling over the volume icon changes the volume.

**To quit:** right-click Task view, or an empty part of the top bar, and choose "Quit and bring back the taskbar". If the app crashes, the normal taskbar comes back by itself.

## How it works

It is a WinUI 3 app with the taskbar's own acrylic. The real taskbar keeps running, but invisible. The app reads your pins, status icons and weather from it, so they always match Windows. Start, quick settings, notifications, the calendar and the right-click menus are the real ones, moved next to the dock and the top bar.

The movements of the dock follow the real taskbar, measured from films of it at 60 pictures per second. If animation effects are turned off in Windows, the dock does not animate either.

The dock keeps the order of the icons in a file of its own, `%LOCALAPPDATA%\FloatingDesktop\order.txt`, from the first time you drag one. Win+1 to Win+0 then follow that order. Delete the file to get the order of the taskbar back.

Panels slide away from the edge the taskbar is on. So while a panel of the top bar is open, the app sets the taskbar's position (Settings > Personalization > Taskbar) to the top, and right after that back to the bottom. When you quit, you get back the position you had.

| File | What it does |
| --- | --- |
| `Bar.cs` | The windows themselves: no frame, never take the focus, keep their strip of the screen clear |
| `Dock.cs`, `TopBar.cs`, `Preview.cs` | What you see |
| `Taskbar.cs`, `Apps.cs` | Reading the real taskbar, the open windows and the app icons |
| `Panels.cs` | Opening Windows' own panels in the right place and direction, the keyboard shortcuts for them, and moving the panels of your apps under their icons |
| `Tray.cs` | The icons of your apps |
| `Weather.cs` | The weather picture |
| `design/icon.py` | Draws the app icon: `icon.ico`, `design/logo.svg` and `design/logo.png` |

## Build

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). On an ARM PC, write `ARM64` instead of `x64`.

```
dotnet build -c Release -p:Platform=x64 -o out
out\FloatingDesktop.exe
```

To make the one-file version of the releases:

```
dotnet publish -c Release -p:Platform=x64 -p:PublishSingleFile=true -o release
```

`out\FloatingDesktop.exe --check` tests the parts that can be tested without a screen, and writes the result to `%LOCALAPPDATA%\FloatingDesktop\check.txt`.

## Not there yet

- The search pill
- More than one screen: the dock is on the main one
- Number badges on icons
- Starting with Windows

## Good to know

- Tried on one Windows 11 PC (ARM, version 26H2, 200 % scale, English). It relies on how the taskbar is built inside, so a Windows update can break parts of it.
- Windows has no way to reorder its own taskbar from outside. So after you quit, the taskbar shows the icons in the order they had there.
- An app that keeps moving its panel back to the bottom gets its way after a few tries, and the panel stays there.
- Notifications and the calendar slide in from the right, as they always do in Windows.
- On a Windows version without the taskbar position setting, the panels will most likely still slide up. That is not tested.
- When you change the display scale, the bars disappear for a moment and come back in the new size after 2 to 5 seconds.
- Start's right-click menu can flash in its old place for one frame as it opens.
- The weather is the one Windows shows in the taskbar. The app only downloads its picture, from Microsoft's server `assets.msn.com`, and keeps a copy.
