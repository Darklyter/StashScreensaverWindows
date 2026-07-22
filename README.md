# Stash Screensaver for Windows

A dynamic, scattered-collage screensaver for Windows that pulls images directly from your
[Stash](https://github.com/stashapp/stash) server over GraphQL. It's a Windows port of the
Android TV version, reproducing its look and timing and extending it to **up to 4 monitors**.

Built on **.NET 8 + WPF** with **zero third-party dependencies** — everything is Microsoft
first-party, and it publishes to a single self-contained `.scr` that needs nothing installed on
the target PC.

## Features

- **Scattered-collage layout** — tilted photos with palette-matched borders, real drop shadows,
  and high-quality decode at each monitor's native pixel size (per-monitor-v2 DPI aware).
- **Fills the screen automatically** — images are packed at a baseline size (with random ±scale
  variance) until ~75% of each screen is covered, so the number of photos is emergent and adapts
  to each picture's orientation and each monitor's shape.
- **Up to 4 monitors** — one independent scatter per screen, all drawing from one shared pool so
  the same image never appears on two monitors at once.
- **Weighted pool** — optionally bias the pool toward specific Tags, Performers, or Studios with
  percentage weights (e.g. Tag "Blonde" 50%, Performer X 75%).
- **Filtering** — orientation (portrait / landscape / both), resolution > HD, included/excluded
  tag IDs, and studio IDs with optional child-studio depth.
- **Organic timing** — each image cycles on its own randomized timer (base delay ± variance),
  staggered so transitions never sync up, with endless silent background refill.
- **Configurable** — server address/port, scale variance, timing, background color, max monitors,
  and the weighted-pool rows, all via the settings dialog (with a Test Connection button and a
  Preview Full Screen button).

## Requirements

- Windows 10/11.
- A Stash server reachable on your network (cleartext HTTP to a LAN IP is supported).
- To build: the **.NET 8 SDK**. (The published `.scr` is self-contained and needs no runtime.)

## Build & Package

```powershell
# From the StashScreensaverWindows folder:
./publish.ps1
```

This produces `dist\StashScreensaver.scr` (a self-contained single-file build). For a quick
debug build instead:

```powershell
dotnet build -c Debug
# run modes:  StashScreensaver.exe /s   (show)   /c   (settings)   /p <hwnd>  (preview)
```

## Install

1. Right-click `dist\StashScreensaver.scr` → **Install** (or copy it to `C:\Windows\System32`).
2. In Windows **Screen Saver Settings**, select **Stash Screensaver**.
3. Click **Settings…** to set your server address/port and options, and use **Test Connection**
   to confirm reachability.

You can also run it directly: `StashScreensaver.scr /c` to configure, `/s` to show.

## How it works

`.scr` files are renamed executables that Windows launches with `/s` (show), `/c` (configure),
or `/p <hwnd>` (preview). On show, one borderless top-most window is created per monitor; a
splash is displayed while the first batch of images is fetched from Stash; each monitor then
computes its own non-overlapping scatter and begins cycling images with cross-fades. It exits on
any mouse movement, click, or key press.

## Project structure

- `Core/` — `StashClient` (GraphQL), `PoolComposer` (weighted pool), `ImagePool`
  (shuffle-queue + refill + cross-monitor dedup), `LayoutPlanner` (fill-based scatter),
  `ImageService` (download + cache + decode), `PaletteExtractor` (border color).
- `Presentation/` — `ScreensaverController`, `MonitorWindow`, `ImageSlot`.
- `Config/` — `AppConfig`, `ConfigStore` (JSON in `%APPDATA%\StashScreensaver`), `WeightedCriterion`.
- `Settings/` — `ConfigWindow`. `Preview/` — static `/p` card. `Interop/` — Win32 monitor/window.

## Notes

- Preview in the tiny Screen Saver Settings pane is a static card by design (live preview there
  is intentionally out of scope).
- Weighted-pool proportions are approximate (criteria overlap and availability vary).
- Tag/studio filters query at the gallery level (matching the original Android app); performer
  weights query at the image level.
