# Athan Time

Athan Time is an offline desktop app for prayer times, Athan reminders, and
Adhkar on Windows, macOS, and Linux. It works without an account and keeps
your settings on your computer.

[Download Athan Time](https://github.com/Cophla/AthanTime.Net/releases)

## What you can do

- **Follow prayer times.** See the five daily prayers, the next prayer countdown,
  and Shoroq (sunrise) as a separate time.
- **Choose your reminders.** Set alerts before, at, or after Athan. Use the
  included recordings or your own Ogg Vorbis audio.
- **Read Adhkar offline.** Set daily schedules for morning, evening, and general
  Adhkar from *Hisnul Muslim*. Read the Arabic text with meanings in all eight
  app languages, with optional word-by-word highlighting. Add your own readings
  and set a separate daily schedule from the Personalized Adhkar panel.
- **Take movement breaks.** Set optional reminders to step away from the screen
  and add your own ideas. [Movement break guide](docs/MOVEMENT-BREAKS.md)
- **Make it yours.** Choose light or dark mode, start the app at sign-in, and
  back up or restore your settings from **Settings → General**.

Available in English, Arabic, French, Spanish, Turkish, German, Indonesian, and Urdu.

## Requirements and setup

| System | What to download and open |
| --- | --- |
| Windows x64 | Run the Setup file, or extract the Portable ZIP and open the app. |
| macOS 15 or later | Choose the Intel or Apple Silicon ZIP, extract it, and open **Athan Time.app**. |
| Linux desktop | Choose the x64 or ARM64 ZIP, extract it, and run the included **Launch-Athan-Time.sh** launcher. |

Regular downloads include .NET. Downloads labeled **Runtime-Not-Included**
require a separate .NET installation. Windows Setup offers Microsoft's
download page if .NET is missing. For a ZIP, follow the included
**INSTALL-DOTNET-RUNTIME.txt** before opening the app.

Keep the app running and your computer awake to receive reminders. On first launch,
confirm or change the suggested city.
Calculated prayer times may differ from your local mosque's timetable.
Prayer times display seconds. Estimated daylight shows the time between
sunrise and sunset for the selected date, before any prayer-time offsets.

Automatic GitHub update checks are on for new installs and turn back on after
an upgrade. Turn them off in **Settings → General**.

This is a beta. Windows and macOS may warn or block launch because the
downloads are unsigned. See the [installation guide](packaging/README.txt)
for setup, updates, and removal.

## Technology

Built with C# 15, .NET 11, Avalonia for the desktop interface, and SQLite
for offline city search and movement-break data. Building from source
requires the .NET 11 SDK. [Build and packaging guide](docs/PACKAGING.md)

## Support and project links

Open **Settings → General → About** to see the app version, .NET runtime,
operating system and app architecture. Include these details when reporting a problem.

- Email [athantimedotnet@gmail.com](mailto:athantimedotnet@gmail.com).
- [Product requirements](docs/REQUIREMENTS.md)
- [Developer and AI-agent guide](AGENTS.md)
- [Third-party notices and credits](THIRD-PARTY-NOTICES.md)
