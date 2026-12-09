<h1 align="center">Stash Screensaver for Windows</h1>

<p align="center">
  A dynamic, scattered-collage screensaver that pulls media straight from your
  self-hosted <a href="https://github.com/stashapp/stash">Stash</a> server —
  spread across up to four monitors.

  Please note: this was 100% vibe coded, and made due to a bit of boredom.  I make absolutely no claims to the quality of the code.  You can download the compiled .SCR file from the Releases, or if you're scared by downloading a random screen saver binary, feel free to compile it yourself.  It's pretty easy.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D6?logo=windows&logoColor=white">
  <img alt=".NET" src="https://img.shields.io/badge/.NET%208-WPF-512BD4?logo=dotnet&logoColor=white">
  <img alt="Dependencies" src="https://img.shields.io/badge/runtime%20dependencies-zero-2ea44f">
  <img alt="Tests" src="https://img.shields.io/badge/tests-MSTest-blueviolet">
</p>

---

Photos are pulled from Stash over GraphQL and scattered across each screen as tilted,
palette-bordered, drop-shadowed frames that fade in and out on their own gentle rhythm. It's a
Windows port of an Android TV screensaver, rebuilt in **.NET 8 + WPF** with **zero third-party
runtime dependencies** — it publishes to a single self-contained `.scr` that needs nothing but
Windows on the target PC.

> [!NOTE]
> Stash typically serves adult media. This project is just a screensaver client for it and
> contains no media of its own.

## ✨ Features

**Layout & look**
- **Scattered collage** — tilted frames with palette-matched borders, real drop shadows, and
  high-quality decode at each monitor's native pixel resolution (Per-Monitor-V2 DPI aware).
- **Fills the screen automatically** — images pack at a baseline size (with random ±scale
  variance) until a target coverage is reached, so the number of photos is *emergent* and adapts
  to each picture's orientation and each monitor's shape and DPI.
- **Ken Burns drift** — optional slow zoom on each photo while it's displayed.

**Multi-monitor**
- Drives **up to 4 monitors**, each with its own independent scatter, all drawing from one shared
  pool so the same image never appears on two screens at once.
- **Display hotplug aware** — plugging/unplugging a monitor or changing resolution rebuilds the
  collage automatically, mid-run.

**Content selection**
- **Weighted pool** — bias the pool toward specific **Tags, Performers, or Studios** with
  percentage weights (e.g. Tag *Blonde* 50%, Performer *X* 75%).
- **Filtering** — orientation (portrait / landscape / both, with a portrait-vs-landscape split),
  resolution > HD, included/excluded tag IDs, and studio IDs with optional child-studio depth.
- **Marker preview videos** *(optional)* — mixes looping Stash scene-marker previews into the
  collage. See [Marker Videos](#-marker-videos-optional) below.

**Behavior**
- **Organic timing** — every frame cycles on its own randomized timer, staggered so transitions
  never sync up. Each slot prefetches its next image during the dwell, so swaps never wait on the
  network.
- **Endless** — silent background refill keeps a fresh, non-repeating stream flowing.
- **Debug overlay** — press **`D`** while it's running to toggle per-image metadata (name, IDs,
  studio, performers, tags) plus a live **CPU / FPS / memory HUD**. Every *other* key exits.

## 📋 Requirements

| | |
|---|---|
| **OS** | Windows 10 or 11 |
| **Server** | A reachable [Stash](https://github.com/stashapp/stash) instance (cleartext HTTP to a LAN address is fine; API key supported) |
| **To build** | [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) |
| **Optional** | *WebP Image Extensions* (Microsoft Store) for local playback of animated-WebP marker previews |

The published screensaver is **self-contained** — the target PC does **not** need the .NET
runtime installed.

## 🚀 Quick Start

```powershell
git clone https://github.com/Darklyter/StashScreensaverWindows.git
cd StashScreensaverWindows

# Build, install for the current user, and register as the active screensaver (no admin):
./install.ps1
```

Then open **Windows Screen Saver Settings → Settings…**, enter your Stash server address/port
(and API key if your server requires one), and hit **Test Connection**.

<details>
<summary><b>Other install options</b></summary>

```powershell
./install.ps1 -TimeoutMinutes 10   # also set the idle timeout to 10 minutes
./install.ps1 -SkipBuild            # reinstall the existing dist\ build without rebuilding
./publish.ps1                       # just build dist\StashScreensaver.scr, don't install
```

`install.ps1` copies the build to `%LOCALAPPDATA%\StashScreensaver` and points Windows at it via
`HKCU` — no administrator rights and no writing to `System32` required. To uninstall, set Screen
Saver Settings to another screensaver (or None), then delete the `%LOCALAPPDATA%\StashScreensaver`
folder (the program and its image cache) and, to remove your settings too,
`%APPDATA%\StashScreensaver`.

Prefer to place it yourself? After `./publish.ps1`, right-click the generated
`dist\StashScreensaver.scr` → **Install**, or copy it anywhere and point Screen Saver Settings
at it.
</details>

<details>
<summary><b>Run it directly (for testing)</b></summary>

A `.scr` is just a renamed executable. After building:

```powershell
dist\StashScreensaver.scr /c   # open the settings dialog
dist\StashScreensaver.scr /s   # run full-screen now (move the mouse to exit)
```
The settings dialog also has a **Preview Full Screen** button.
</details>

## ⚙️ Configuration

All settings live in a single dialog (Screen Saver Settings → **Settings…**, or `… /c`) and are
stored as JSON in `%APPDATA%\StashScreensaver\config.json`. Every field has a hover tooltip.

| Group | Options |
|---|---|
| **Server** | Address, port, optional API key, **Test Connection** |
| **Images** | Batch size, orientation + portrait/landscape %, scale variance, target screen coverage |
| **Timing** | Refresh delay and its random variance |
| **Display** | Max monitors, background color, Ken Burns drift |
| **Filters** | Included/excluded tag IDs, included studio IDs, child studios, gallery metadata |
| **Weighted Pool** | Any number of Tag / Performer / Studio rows with target % weights |
| **Marker Videos** | Enable, and video slots per monitor |
| **Image Cache** | Disk cache size, current usage, and a **Clear Cache** button |
| **Debug** | Metadata overlay (also toggled live with `D`) |

**Files on disk**

| Path | Contents |
|---|---|
| `%APPDATA%\StashScreensaver\config.json` | Settings |
| `%APPDATA%\StashScreensaver\markers.json` | Marker-scan progress and verified markers |
| `%LOCALAPPDATA%\StashScreensaver\cache\` | Downloaded image cache (pruned to the size limit at startup) |
| `%TEMP%\stash_saver.log` | Diagnostic log, reset each session |

## 🎞️ Marker Videos (optional)

When enabled, the screensaver mixes looping scene-marker previews in among the photos — but
**only markers whose preview media has actually been generated in Stash** (Stash's own
`/preview` endpoint silently falls back to a static image when nothing was generated). A gentle
background scanner discovers eligible markers with tiny ranged probes and **persists its progress
and results across sessions**, so a large library is verified incrementally over time rather than
all at once.

Playback path:
- **Animated WebP** previews are decoded and looped locally when the Windows **WebP Image
  Extensions** codec is installed (free, from the Microsoft Store) — cached, with no repeated load
  on your server.
- Otherwise the app falls back to streaming the marker's short MP4 preview.

## 🧠 How It Works

Windows launches a `.scr` with `/s` (show), `/c` (configure), or `/p <hwnd>` (preview). On
**show**, one borderless top-most window is created per monitor; a splash shows while the first
batch is fetched from Stash, then each monitor computes its own non-overlapping scatter and starts
cycling frames with cross-fades. It exits on any mouse move, click, wheel, or keypress (except
`D`, which toggles the debug overlay).

## 🛠️ Development

```powershell
dotnet build            # debug build
dotnet test             # MSTest suite: layout math, pool dedup, query builder, address parsing
./publish.ps1           # self-contained single-file .scr into dist/
```

**Project layout**

```
src/StashScreensaver/
├─ Core/          StashClient (GraphQL) · PoolComposer (weighted pool) · ImagePool
│                 (shuffle-queue + refill + cross-monitor dedup) · LayoutPlanner
│                 (fill-based scatter) · ImageService (download + cache + decode)
│                 · PaletteExtractor · MarkerScanner / MarkerStore
├─ Presentation/  ScreensaverController · MonitorWindow · ImageSlot · VideoSlot
├─ Config/        AppConfig · ConfigStore (JSON) · WeightedCriterion
├─ Settings/      ConfigWindow          Preview/  static /p card
├─ Interop/       Win32 monitor + window helpers
├─ Diagnostics/   Log (file logger) · PerfMonitor (CPU / FPS / memory HUD)
└─ Program.cs / App.cs   entry point + argument routing
tests/            MSTest unit tests
```

Everything is Microsoft first-party: `HttpClient` + `System.Text.Json` for GraphQL, WPF/WIC for
imaging, no external NuGet packages at runtime.

## 📝 Notes & Caveats

- **Cleartext HTTP to a LAN address is supported by design** (typical for a self-hosted Stash);
  use an API key if your server requires authentication.
- **Weighted-pool proportions are approximate** — criteria can overlap and availability varies.
- **Metadata level:** if your library attaches tags/performers to *galleries* rather than
  individual images (common), enable **“Also include gallery metadata”** so the overlay and
  performer weighting resolve correctly.
- The tiny preview inside Screen Saver Settings is a **static card** by design; live full-screen
  preview is available via the **Preview Full Screen** button.

## Credits

A Windows/WPF reimagining of an Android TV screensaver, built for [Stash](https://github.com/stashapp/stash).
Provided as-is; no license is currently specified.
