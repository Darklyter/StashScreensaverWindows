# Stash Screensaver for Windows — Scope Document

A Windows port of the Android TV **Stash Screensaver**, reproducing its scattered
tilted-collage look, palette-matched borders, fade cycling, and randomized timing —
extended to drive **up to 4 monitors**, each with its own independent layout and image
set, drawn from a **shared Stash image pool**.

---

## 1. Locked Decisions

| Decision | Choice |
|---|---|
| Language / UI | **C# / .NET 8, WPF** (`net8.0-windows`, `UseWPF=true`) |
| Packaging | **True Windows screensaver** (`.scr`), integrates with Screen Saver Settings, handles `/s` `/c` `/p` |
| Multi-monitor model | **Shared pool, independent layout** — one filter set; each monitor draws its own random images and computes its own scatter |
| Config storage | JSON in `%APPDATA%\StashScreensaver\config.json` (replaces Android `SharedPreferences`) |
| Networking | `HttpClient` + `System.Text.Json` against Stash GraphQL (cleartext HTTP to LAN — no extra config needed on Windows) |

**Design goal:** the *behavior and feel* must match the Android app — same layout math,
same timing constants, same visual rhythm. Rendering internals differ where WPF does it
better.

### 1.1 Dependencies — zero third-party

Deliberately built with **no third-party NuGet packages** (supply-chain minimization).
Everything is Microsoft first-party, shipping with the .NET 8 SDK / Windows Desktop runtime:

| Need | Package | Source |
|---|---|---|
| HTTP + GraphQL POST | `System.Net.Http.HttpClient` | .NET BCL |
| JSON | `System.Text.Json` | .NET BCL (no Gson/Newtonsoft) |
| Image decode + resize | WPF `BitmapImage` / `BitmapDecoder` (WIC) | WPF |
| Image cache (mem + disk) | hand-rolled (`Dictionary` + files in `%LOCALAPPDATA%`) | our code |
| Rotation / fade / shadow / per-monitor windows | WPF | WPF |
| Monitor enumeration | `System.Windows.Forms.Screen` **or** Win32 `EnumDisplayMonitors` | first-party |
| Palette / border color | **hand-rolled** (downscale → histogram → dominant + saturated accent) | our code |

Build toolchain is the Microsoft .NET SDK only. This also makes a clean self-contained
`.scr` publish (no runtime install on the target PC) straightforward. *(ColorThief.NET was
considered for palette extraction but dropped — a ~40-line custom extractor is close enough
and removes the last external dependency.)*

---

## 2. Why WPF (and what gets simpler)

WPF is the natural fit because the Android app's whole visual identity is rotation,
opacity fades, borders, and drop shadows — all first-class in WPF:

- **Rotation AA:** WPF renders rotated elements anti-aliased. The Android "master bitmap
  with 2px transparent margin" hack is **dropped entirely**.
- **Drop shadow:** WPF `DropShadowEffect` is a real shadow (the Android version faked it
  with `elevation = 20f`). We get the effect the README always claimed.
- **Border:** a `Border` element around the `Image` with `BorderBrush` = palette color —
  no drawing onto a larger bitmap.
- **Animation:** `DoubleAnimation` on `Opacity` replaces the `.animate().alpha()` fades.
- **Multi-monitor:** one borderless top-most `Window` per screen; WPF handles independent
  visual trees cleanly on a single dispatcher.

---

## 3. Component Map (Android → Windows)

| Android (Kotlin) | Windows (C#/WPF) |
|---|---|
| `ScreensaverService : DreamService` | `ScreensaverController` + one `MonitorWindow` per screen |
| `SharedPreferences("stash_prefs")` | `AppConfig` (POCO) ↔ `config.json` |
| Glide (load + cache + resize) | `ImageService`: `HttpClient` + memory cache + disk cache (`%LOCALAPPDATA%`), decode at target px |
| OkHttp + Gson GraphQL | `StashClient`: `HttpClient` POST + `System.Text.Json` DTOs |
| Coroutines (`scope.launch`, `delay`) | `async`/`await`, `Task.Delay`, `CancellationToken` |
| `AtomicBoolean` fetch guard | `SemaphoreSlim` / `Interlocked` |
| `androidx.palette` (vibrant/muted/dominant) | **hand-rolled** extractor (downscale + histogram → dominant/accent), no external dep → border color |
| `ImageView` + rotation + alpha + elevation | `Border`→`Image` + `RotateTransform` + `DoubleAnimation` + `DropShadowEffect` |
| `ColorMatrix` desaturate splash | `FormatConvertedBitmap` (Gray32) or grayscale shader |
| Greedy layout planner (`planGlobalInitialLayout`, `repositionImageView`) | **Ported verbatim** into `LayoutPlanner` (pure `Rect` math) |
| `MainActivity` "Test Connection" | "Test Connection" button inside the config dialog |
| `SettingsActivity` | `ConfigWindow` (WPF) launched via `/c` |

---

## 4. Architecture

```
StashScreensaver.exe  →  renamed  →  StashScreensaver.scr
│
├── Program / App entry — parse args:  /s (show) · /c (config) · /p HWND (preview)
│
├── Core (monitor-agnostic, ~direct port of Android logic)
│   ├── StashClient      — builds GraphQL query from filters, fetches ImageData
│   ├── PoolComposer     — runs weighted per-criterion sub-queries, unions + dedups → batch
│   ├── ImagePool        — master list + shuffled queue + pending refill + dedup set
│   ├── LayoutPlanner    — initial global layout + scored reposition (ported math)
│   └── ImageService     — download, mem+disk cache, decode-to-target, palette color
│
├── Presentation
│   ├── ScreensaverController — owns N MonitorWindows, shared ImagePool, lifecycle
│   ├── MonitorWindow         — one borderless fullscreen window per Screen
│   │   └── ImageSlot × displayCount — each runs its own fade/reposition/delay cycle
│   └── SplashOverlay         — loading state per window
│
└── Config
    ├── AppConfig  (POCO)  ↔  config.json
    └── ConfigWindow (WPF settings UI)
```

### Concurrency model
Single WPF dispatcher (UI thread) drives all windows and animations. Network + decode run
on background threads via `async` `HttpClient` / `Task.Run`. Each `ImageSlot` owns an async
loop mirroring `startImageCycle` (fade out → reposition → load → fade in → delay ± variance).

---

## 5. Multi-Monitor Design

- **Enumerate screens** via `System.Windows.Forms.Screen.AllScreens` (or Win32
  `EnumDisplayMonitors`). Use up to 4; a "max monitors" cap is configurable.
- **One `MonitorWindow` per screen**, positioned at that screen's physical bounds,
  borderless, top-most, `WindowStyle=None`.
- **DPI awareness = PerMonitorV2** (app manifest) so each window gets true physical pixel
  dimensions — critical for mixed-DPI setups and for decoding images sharply. This
  replaces the Android `resMode` (auto/high/4k/1080p) logic: we decode each image at the
  target rectangle's **physical** pixel size directly.
- **Shared pool, unique-at-a-time:** all monitors draw from one `ImagePool`. A shared
  "currently displayed" ID set prevents the same image showing on two monitors
  simultaneously (a case the single-screen Android app never had to handle).
- **Independent layout & timing:** each monitor runs its own `LayoutPlanner` pass and its
  own per-slot timers, so scatter and transitions never sync up across screens.
- **Exit on input:** any real mouse move (beyond a small threshold to ignore the spurious
  launch-time move), click, or keypress closes *all* windows and exits.

---

## 6. Screensaver Packaging (`.scr`)

A `.scr` is just a renamed `.exe`. Windows invokes it with:

| Arg | Meaning | Plan |
|---|---|---|
| `/s` | Run fullscreen | Normal path: build all `MonitorWindow`s, start cycling |
| `/c` or `/c:HWND` | Open config dialog | Show `ConfigWindow` (modal) |
| `/p HWND` | Preview in the tiny settings thumbnail | **Simplified** — render a single static collage frame (or a "Stash Screensaver" card) parented into the HWND via `HwndSource` |
| *(none)* | Default → config | Show `ConfigWindow` |

**Preview (`/p`) is the one fiddly bit** — WPF doesn't natively parent into an arbitrary
HWND. Recommendation: ship a lightweight static preview (thumbnail card or one frozen
collage) rather than a live mini-screensaver. Full live preview is possible but not worth
the complexity for v1. *(Flagged as a scope trade-off — confirm you're OK with a static
preview.)*

Install = copy the `.scr` to `C:\Windows\System32` (or right-click → Install), or provide a
small installer. **Decision: self-contained single-file publish** (~150 MB) — bundles the
.NET 8 runtime so the target PC needs nothing installed. (Framework-dependent would be far
smaller but require the .NET 8 Desktop Runtime; revisit only if size becomes a concern.)

---

## 7. Rendering Pipeline (matching the look)

Per image, per slot:
1. `ImagePool.GetNext()` → an `ImageData(id, url, width, height)` not currently on screen.
2. `LayoutPlanner` picks target rect (size from coverage/hero rules) + rotation angle.
3. `ImageService` downloads (disk+mem cached) and **decodes at the rect's physical pixel
   size** (`BitmapImage.DecodePixelWidth/Height`) for sharpness — the `resMode` replacement.
4. Compute border color from the decoded image (hand-rolled dominant/accent extractor →
   mirrors Android's vibrant→muted→dominant fallback; "close is good enough").
5. Compose: `Border{ BorderBrush=paletteColor, Padding, Child=Image }` +
   `DropShadowEffect`, wrapped in a `RotateTransform` at the chosen angle.
6. Cross-fade: `DoubleAnimation` Opacity 0→1 over `FADE_MS` (1000 ms).

**Constants carried over verbatim** for identical feel:

| Constant | Value |
|---|---|
| `FADE_MS` | 1000 ms |
| Border | 3 dp equivalent, palette-derived |
| Initial rotation | ±8° |
| Reposition rotation | ±12° |
| Coverage target | 0.75, backing off by 0.05 to 0.20 |
| Hero chance / size | 20% at 1.1–1.5×; normal 0.85–1.25× |
| Overlap penalty | area × 30 in reposition scoring |
| Placement attempts | 400 initial / 150 reposition |
| Slot start stagger | index × 1500 ms |

---

## 8. Timing (matching)

Per slot, identical to Android:
- Base refresh delay (default **30 s**), ± **variance %** (default **20%**), min **2 s**.
- `MIN_SPLASH_TIME_MS` = 5 s before first reveal.
- Silent background refill when the shuffled queue drops below `displayCount × 3`.

---

## 9. Configuration

`config.json` (global — shared pool model), mapping every Android preference:

- **Server:** address, port → `http://addr:port/graphql`
- **Query:** retrieve count (250), orientation (portrait/landscape/both), included/excluded
  tag IDs, included studio IDs, include child studios
- **Weighted pool (new):** list of `{ type: Tag|Performer|Studio, id, weight% }` rows — see §14
- **Display:** images-per-monitor (4), refresh delay (30 s), delay variance (20%)
- **Appearance:** background color (black/grey/white/custom hex), splash source
- **Windows-specific (new):** max monitors (1–4), per-monitor orientation override *(optional,
  see note)*, decode-quality cap, self-contained vs framework build

> **Note on per-monitor orientation:** you chose the shared-pool model, so v1 uses one
> filter set for all monitors. If you later want (say) a portrait panel to pull PORTRAIT and
> a landscape TV to pull LANDSCAPE, that's a small additive change — a per-monitor
> orientation override — without abandoning the shared architecture. Left as a v2 hook.

`ConfigWindow` (WPF) reproduces `SettingsActivity`'s fields + a **Test Connection** button
(ports `MainActivity.testStashConnection`).

---

## 10. Splash / Loading Screen

Android loads a hardcoded, desaturated Unsplash male/female photo. For Windows:
- Keep the same *concept* (grayscale artistic loading card with progress text per window).
- **Recommendation: bundle local splash images** in the app instead of hot-linking Unsplash
  URLs (removes an external dependency and a first-load internet requirement). Confirm.

---

## 11. Open Questions / Risks

**Resolved:**
- Preview (`/p`) → **static** preview card.
- Splash assets → **bundle local** grayscale images.
- Palette parity → hand-rolled "close enough" extractor, no external dep.
- Weighted-pool semantics → **quota / independent target representation** confirmed
  (weights may sum > 100%, criteria overlap freely, proportions approximate). (§14)
- Distribution → **self-contained** single-file `.scr` (~150 MB, zero-install on target PC).
  Flip to framework-dependent later only if size matters.
- Cross-monitor dedup → **confirmed**: never show the same image on two monitors at once.

**Still open (deferrable to v2):**
1. **Monitor changes mid-run** — hotplug/resolution change handling. v1 snapshots the
   monitor layout at launch (standard screensaver behavior).

---

## 12. Suggested Build Phases

| Phase | Deliverable |
|---|---|
| **0. Skeleton** | `.scr` packaging, arg parsing (`/s /c /p`), per-monitor fullscreen windows, exit-on-input, PerMonitorV2 DPI |
| **1. Data** | `StashClient` GraphQL + DTOs, `AppConfig`/`config.json`, `ImagePool` (queue/shuffle/refill/dedup) |
| **2. Layout** | `LayoutPlanner` — port initial global layout + scored reposition (pure math, unit-testable) |
| **3. Render** | `ImageService` (download/cache/decode-to-target), palette border, rotation, drop shadow, fade cycle, per-slot timing |
| **4. Splash** | Per-window loading overlay (bundled grayscale asset) |
| **5. Config UI** | `ConfigWindow` mapping all settings + Test Connection |
| **6. Multi-mon polish** | Cross-monitor dedup, staggered starts, mixed-DPI verification on 1–4 screens |
| **7. Package** | Publish profile, `.scr` output naming, optional installer, README |

**Rough effort:** a working single-monitor vertical slice (phases 0–3) is the bulk of the
risk and is achievable quickly since the algorithm ports directly; multi-monitor (phase 6)
is mostly window management and the small dedup layer.

---

## 13. What Ports Directly vs. Needs Rework

**Ports almost verbatim (pure logic):**
- GraphQL query construction (tag/studio/orientation filter builder)
- `ImagePool` shuffle-queue + background refill semantics
- `LayoutPlanner` collision/coverage/hero/scoring math + all timing constants

**Needs Windows-native rework:**
- Rendering (WPF elements instead of Glide + master-bitmap canvas)
- Lifecycle (`.scr` args + per-monitor windows instead of `DreamService`)
- Config storage + UI (JSON + WPF instead of SharedPreferences + Activity)
- Image cache + decode-to-target (hand-rolled instead of Glide)
- Palette extraction (ColorThief instead of androidx.palette)

**Dropped (WPF makes obsolete):**
- Master-bitmap transparent-margin anti-aliasing hack
- `elevation`-as-fake-shadow (replaced by real `DropShadowEffect`)
- `resMode` scale-factor math (replaced by PerMonitor DPI + decode-at-physical-size)

---

## 14. Weighted Image Pool (new feature)

Extends the single-filter Android model into a **weighted composition** of the image pool.
Each weighted criterion targets a share of the pool; images are then drawn randomly from the
composed pool as before.

### Model — quota / independent target representation
Each row is `{ type: Tag | Performer | Studio, id: <numeric Stash id>, weight: <percent> }`.
A weight is the **target fraction of the pool that should match that criterion**. Weights are
**independent** — they may sum to more than 100%, and one image may satisfy several criteria.

> Example: `Tag "Blonde" 50%` + `Performer "Mia Malkova" 75%` → aim for ≥ ~50% of the pool
> Blonde-tagged and ≥ ~75% Mia (an image that is both counts toward both). Sum = 125% is
> valid.

*(This is the assumed interpretation — see §11 open Q1. The rejected alternative is
normalizing weights into mutually-exclusive shares, which would contradict the >100% example.)*

### Composition algorithm (`PoolComposer`), run on **every** batch (initial + each refill)
Because batches re-pull continuously (§8), weighting runs each time, not just at start.

1. For each criterion `i` with weight `wᵢ`: issue a `findImages` query filtered to **just**
   that criterion, `sort: random`, `per_page ≈ ceil(wᵢ × poolSize)`.
   - **Global constraints are injected into every sub-query**: orientation, `resolution >
     STANDARD_HD`, and any hard-excluded tags. Weighting composes *within* the base filters.
   - Tag → `tags` filter; Performer → `performers` filter; Studio → `studios` filter
     (with child-studio depth as today).
2. **Union** all returned images and **dedup by image id** (overlap counts once).
3. **Top-up:** if the union is smaller than `poolSize` (weights summed < 100%, or criteria
   under-supplied), fill the remainder with a general constrained random query. If weights
   sum ≥ 100%, skip top-up.
4. Shuffle → hand to `ImagePool`'s queue. Display-time selection is unchanged (plain random).

### Behavior & limits
- **Approximate, not exact:** realized proportions track targets but drift due to criterion
  overlap and limited availability (a tag/performer may have fewer images than its quota).
  Acceptable by design.
- **Cost:** one extra HTTP call per criterion per batch — negligible for a handful of rows.
- **Requires** performer filtering + numeric performer IDs (same pattern as existing tag/
  studio IDs). The config UI gains an add/remove list of weighted rows with a type dropdown.
- **Interaction with legacy filters:** the simple "included tags/studios" fields still work
  for users who don't want weighting; when weighted rows are present they drive the pool and
  "included" fields can be treated as additional global constraints (final wiring TBD in
  config-UI phase).

### Effort
Additive and self-contained: a `PoolComposer` in front of `ImagePool`, plus a repeating
config-row section in the settings dialog. No change to layout, rendering, or timing.
