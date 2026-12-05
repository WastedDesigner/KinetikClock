# Kinetik Clock: world clock widget for the Windows desktop

[![Latest release](https://img.shields.io/github/v/release/WastedDesigner/KinetikClock?label=download)](../../releases/latest)
[![License: GPL v3](https://img.shields.io/github/license/WastedDesigner/KinetikClock)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)

**Kinetik Clock** is a free, open-source **world clock desktop widget for Windows 11 and Windows 10**. It shows the time in as many places as you like, each with a small analog dial that turns dark at night, so you can see at a glance who's awake.

It's a small portable app with no installer and no account. It's a companion to [Kinetik Stats](https://github.com/WastedDesigner/Kinetik), the taskbar system monitor, and [Kinetik Calendar](https://github.com/WastedDesigner/KinetikCalendar), and shares their look.

<p>
  <img src="screenshots/widget.png" alt="Kinetik Clock in Signal Dark, with the home city as an orange block" width="300">
  <img src="screenshots/widget-light.png" alt="Kinetik Clock in Signal Light" width="300">
</p>
<p>
  <img src="screenshots/widget-bigtype.png" alt="The Big type style in Signal Dark" width="300">
  <img src="screenshots/widget-runner.png" alt="Kinetik Clock in Runner Dark" width="300">
  <img src="screenshots/widget-runner-light.png" alt="Kinetik Clock in Runner Light" width="300">
</p>
<img src="screenshots/tools-alarms.png" alt="The alarms and timers window in Signal Dark" width="760">
<img src="screenshots/tools-alarms-light.png" alt="The alarms window in Signal Light" width="760">

> **About this project:** I made this for my own desktop and decided to share it in case anyone else finds it useful. If you run into a bug or have an idea for a feature, please [open an issue](../../issues).

## What's new in 3.1

- **A new alarms and timers window** in the same Signal layout as Kinetik Notes and Calendar: a list of tools on the left (Alarms, Timer, Stopwatch, Focus, Meeting planner), the page in the middle with a big Impact count and heading, and a right rail with what rings next, what is running and your next calendar event. Click an alarm's time or label to change it, tap the day chips to switch days, and start a timer with one click.
- **Fewer themes:** the widget now has just four: **Signal Dark**, **Signal Light**, **Runner Dark** and **Runner Light** (yellow, Bahnschrift type), plus Match Windows and Match app theme. Anyone on an older theme is moved to Signal Dark.
- Runner Dark and Runner Light are also in the shared app theme. **Runner Light uses light blue** instead of yellow (3.1.1), so it shows up on a light background.

## What's new in 3.0

- **The Signal look**, shared with Kinetik Stats, Notes, Hub and Calendar: a square card with an orange rule across the top, a header with the weekday in Impact and the date, a solid orange block for your first place, Impact times and a ruled footer. **Signal Dark** and **Signal Light** are the new widget themes and the new default; the **Big type** style turns the first place into a huge time.
- **App theme:** Signal Dark, Signal Light and a Signal orange accent are added to the shared app theme, so the settings window and menus can match. An older install is moved to Signal Dark once, and every other theme is still there.
- Still on **.NET 10**.

## What's new in 2.2

- **Alarms and timers:** right-click → *Alarms and timers…* opens a window with **Alarms** (repeat every day, weekdays, weekends or once; an alarm window with Snooze and a repeating sound), **Timer** (several at once), **Stopwatch** with laps, and a **Focus** (Pomodoro) timer with short and long breaks. Running timers count down in a line under the clocks. Timers, the stopwatch and the focus timer last only while the app runs; alarms are saved.
- **Meeting planner:** pick two places and your working hours, and see the hours you are both at work.
- **Next calendar event:** a line under the clocks shows the next event from Kinetik Calendar ("Design review in 25 min"). Switch it off in Settings → Clocks.

## What's new in 2.0

Part of the Kinetik apps, with [Kinetik Stats](https://github.com/WastedDesigner/Kinetik) (the taskbar monitor, called just Kinetik until its v4.0), [Kinetik Hub](https://github.com/WastedDesigner/KinetikHub) and the other desktop widgets.

- **A settings window** (right-click → **Settings…**) in the style of Kinetik Stats': add, rename, reorder and remove places, choose dials or compact, 24-hour time, seconds and time differences, then Look, Placement, General and About.
- **App theme:** one theme and accent colour for every Kinetik app's windows and menus: Match Windows, Graphite, OLED black, Midnight, Nord, Mocha, Forest, Light or Paper, with a Sky, Violet, Mint, Amber, Rose or Coral accent or your Windows accent. Pick it in Settings → General, under **App theme** in the right-click menu, in Kinetik Hub or in Kinetik Stats, and every app follows.
- **Widget themes:** new **OLED black** and **Mocha**, and **Match app theme**, which uses the app theme and accent colour.
- **New icon** in the Kinetik apps' "Graphite glass" style.

## Features

- **Any number of places**, each with its own name and Windows time zone (daylight saving handled by Windows)
- **Analog dial per place** that turns dark at night
- **Themes** in the Kinetik apps' style, a choice of fonts, size and background opacity
- **Placement:** drag anywhere, snap to edges, lock position
- **Settings backup** next to the exe, offered again on a fresh Windows

## Download and use

1. Download `KinetikClock.zip` from [Releases](../../releases/latest) and extract it anywhere.
2. Run `KinetikClock.exe`. Right-click the widget for places, style, size, placement and backup.

Settings are kept in `HKCU\Software\KinetikClock`. The app makes no network connections.

## Requirements

Windows 10 or 11 (64-bit) with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64).

## Building from source

Needs the .NET 10 SDK: `dotnet publish -c Release -p:PublishSingleFile=true -p:DebugType=none -o .` writes `KinetikClock.exe` in this folder.

`KinetikClock.exe --demo` runs a separate copy with made-up places that reads and saves no settings, which is how the screenshots were made. Add `--theme Light` (or any theme name) or `--light` for Signal Light, `--style N` for a style, and `--shot file.png` to save the rendered card. `--tools Alarms` opens the alarms and timers window, and `--toolshot file.png` saves it.

## Tests and packaging

`python tests/run-tests.py` runs the regression checks (no window opens). `powershell -File package.ps1 -App KinetikClock` (after the publish above) makes the release zip, checking every file in it against its SHA-256 hash. The shared support code (`SuiteSupport.cs`) is compiled into the exe, so there's no extra DLL.

## License

[GPL-3.0-or-later](LICENSE). Copyright © 2026 Akila Sella Hennedige.
