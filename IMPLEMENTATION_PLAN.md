# Stash Screensaver for Windows — Implementation Plan

Companion to `StashScreensaver_Windows_SCOPE.md` (the scope/decisions doc, same folder). This plan is
the actionable build sequence: solution layout, project config, phase-by-phase tasks with
acceptance criteria, and sketches for the trickiest ports.

**Stack recap:** C# / .NET 8 + WPF · self-contained `.scr` · zero third-party NuGet deps ·
up to 4 monitors (shared pool, independent layouts, cross-monitor dedup) · look & timing
ported verbatim from the Android app.

---

## 1. Solution & Project Layout

```
StashScreensaverWindows/
├── StashScreensaverWindows.sln
├── IMPLEMENTATION_PLAN.md            (this file)
├── src/
│   └── StashScreensaver/
│       ├── StashScreensaver.csproj
│       ├── app.manifest              PerMonitorV2 DPI awareness
│       ├── Program.cs                [STAThread] entry — parse /s /c /p, route
│       ├── App.xaml(.cs)             WPF app; no StartupUri (routing is manual)
│       │
│       ├── Config/
│       │   ├── AppConfig.cs          POCO mirroring all settings
│       │   ├── WeightedCriterion.cs  { CriterionType, Id, WeightPercent }
│       │   └── ConfigStore.cs        load/save %APPDATA%\StashScreensaver\config.json
│       │
│       ├── Core/
│       │   ├── ImageData.cs          record(Id, Url, Width, Height)
│       │   ├── RectI.cs              int rect + Intersects/IntersectArea (ports android.Rect use)
│       │   ├── StashDtos.cs          System.Text.Json response models
│       │   ├── StashClient.cs        GraphQL query builder + POST
│       │   ├── PoolComposer.cs       weighted per-criterion sub-queries → union+dedup
│       │   ├── ImagePool.cs          master list + shuffled queue + refill + cross-monitor dedup
│       │   ├── LayoutPlanner.cs      ported planGlobalInitialLayout + repositionImageView math
│       │   ├── PaletteExtractor.cs   hand-rolled dominant/accent border color
│       │   ├── ImageCache.cs         memory (Dictionary) + disk (%LOCALAPPDATA%) cache
│       │   └── ImageService.cs       download → cache → decode-at-target-px (WIC)
│       │
│       ├── Presentation/
│       │   ├── ScreensaverController.cs  owns N MonitorWindows + shared ImagePool; lifecycle
│       │   ├── MonitorWindow.xaml(.cs)   borderless fullscreen window + splash overlay
│       │   └── ImageSlot.cs              one image's fade→reposition→load→delay loop
│       │
│       ├── Preview/
│       │   └── PreviewHost.cs         static /p card parented into the supplied HWND
│       │
│       ├── Settings/
│       │   └── ConfigWindow.xaml(.cs)  settings UI + Test Connection + weighted-rows editor
│       │
│       └── Assets/
│           └── splash_female.jpg, splash_male.jpg   bundled grayscale (Resource)
├── publish/                          self-contained output → StashScreensaver.scr
└── README.md
```

> The scope doc (`StashScreensaver_Windows_SCOPE.md`) lives alongside this plan in the
> `StashScreensaverWindows/` folder. Android source is referenced via `../StashScreensaver/`.

---

## 2. Project Configuration

**`StashScreensaver.csproj`**
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <UseWindowsForms>true</UseWindowsForms>   <!-- Screen.AllScreens; or drop + P/Invoke -->
    <Nullable>enable</Nullable>
    <LangVersion>latest</LangVersion>
    <ApplicationManifest>app.manifest</ApplicationManifest>
    <StartupObject>StashScreensaver.Program</StartupObject>
    <AssemblyName>StashScreensaver</AssemblyName>
  </PropertyGroup>
  <!-- No PackageReference entries: zero third-party dependencies. -->
</Project>
```

**Publish (self-contained single-file `.scr`)**
```
dotnet publish src/StashScreensaver -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
# then: rename publish/StashScreensaver.exe -> StashScreensaver.scr
```
A post-publish step (or the README) handles the `.exe → .scr` rename. Right-click the `.scr`
→ **Install**, or copy to `C:\Windows\System32`, to register it in Screen Saver Settings.

**`app.manifest`** — declare PerMonitorV2 so each window gets true physical pixels:
```xml
<application xmlns="urn:schemas-microsoft-com:asm.v3">
  <windowsSettings>
    <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
    <dpiAware  xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware>
  </windowsSettings>
</application>
```

---

## 3. Entry & Argument Routing (`Program.cs`)

Windows invokes the `.scr` with:

| Args | Action |
|---|---|
| `/s` | Fullscreen show → `ScreensaverController.Run()` |
| `/c` or `/c:<hwnd>` or *(none)* | `ConfigWindow` (modal) |
| `/p <hwnd>` | `PreviewHost` static card parented into `<hwnd>` |

```csharp
[STAThread]
static int Main(string[] args)
{
    var (mode, hwnd) = ParseArgs(args);   // case-insensitive; handle "/c:123", "/p 456"
    var app = new App();
    return mode switch
    {
        Mode.Show    => app.RunScreensaver(),
        Mode.Preview => app.RunPreview(hwnd),
        _            => app.RunConfig(),
    };
}
```
Edge cases to handle: `/S` casing, `/c:HWND` colon form, `/p` with HWND as `args[1]`, and the
spurious startup mouse-move (record initial cursor pos; only exit on movement beyond ~a few px).

---

## 4. Build Phases

Each phase is independently runnable/verifiable. Phases 0–3 are the vertical slice (single
monitor, real images cycling) and carry essentially all the risk; 4–7 are additive.

### Phase 0 — Skeleton & screensaver plumbing
- Create solution, project, `app.manifest`, `Program.cs` arg routing, `App` with the three
  entry paths.
- `/s`: open **one** borderless, top-most, fullscreen `MonitorWindow` on the primary screen
  with a solid background; exit on real mouse move / click / keypress.
- Stub `/c` (empty window) and `/p` (solid card in the HWND).
- **Acceptance:** register as a screensaver, it activates on idle, fills the primary screen,
  and dismisses on input. Preview pane shows the static card without crashing.

### Phase 1 — Data layer (Stash + config + pool)
- `AppConfig` + `ConfigStore` (JSON in `%APPDATA%`), with the Android defaults
  (server `192.168.1.71:9999`, retrieve 250, display 4, refresh 30s, variance 20%, etc.).
- `StashDtos` + `StashClient`: port the GraphQL query builder from
  `fetchImagesFromStash` ([ScreensaverService.kt:321-420](../StashScreensaver/app/src/main/java/com/stash/screensaver/ScreensaverService.kt#L321-L420)) —
  orientation + resolution>HD + tag/studio filters; parse `id`, `paths.image`,
  `visual_files[0].{width,height}`.
- `ImagePool`: port the shuffle-queue + silent-refill semantics from `getNextImageData`
  ([ScreensaverService.kt:422-444](../StashScreensaver/app/src/main/java/com/stash/screensaver/ScreensaverService.kt#L422-L444)):
  initial batch, background refill when `queue.Count < displayCount*3`, swap pending in when
  drained. Add the **cross-monitor dedup** set (`HashSet<string>` of on-screen IDs).
- **Acceptance:** a console/manual test prints N unique `ImageData` from the live server;
  refill triggers as the queue drains; no duplicate ID is handed out while still on screen.

### Phase 2 — Layout planner
- `RectI` (int rect: `Width/Height/Intersects/IntersectArea`).
- `LayoutPlanner.PlanInitial(screenW, screenH, images, displayCount)` → ports
  `planGlobalInitialLayout` ([:253-319](../StashScreensaver/app/src/main/java/com/stash/screensaver/ScreensaverService.kt#L253-L319)):
  coverage 0.75 backing off by 0.05 → 0.20, 400 attempts/image, 2%-screen overlap buffer,
  ±8° tilt.
- `LayoutPlanner.Reposition(index, screenW, screenH, imgData, currentRects)` → ports
  `repositionImageView` ([:446-506](../StashScreensaver/app/src/main/java/com/stash/screensaver/ScreensaverService.kt#L446-L506)):
  150 scored candidates, 20% hero at 1.1–1.5×, overlap penalty ×30, ±12° tilt, size clamp
  `[250, 0.95*screenH]`.
- Keep the exact constants (see scope §7). Deterministic-seed a `Random` in tests to verify
  no-overlap and coverage behavior.
- **Acceptance:** unit tests confirm initial layouts place all slots without overlap and
  reposition avoids high-overlap placements. Pure logic — no UI needed.

### Phase 3 — Rendering & the image cycle (single monitor)
- `ImageCache` (mem `Dictionary<string,byte[]>` capped + disk under `%LOCALAPPDATA%`, keyed
  by URL hash) and `ImageService.LoadAsync(url, targetW, targetH)` → decode with WIC
  (`BitmapImage.DecodePixelWidth/Height`) at the rect's **physical** px size.
- `PaletteExtractor.BorderColor(BitmapSource)` → downscale to ~16×16, histogram, pick a
  saturated accent with dominant fallback (mirrors Android vibrant→muted→dominant).
- `ImageSlot`: port `startImageCycle` ([:508-604](../StashScreensaver/app/src/main/java/com/stash/screensaver/ScreensaverService.kt#L508-L604)) —
  async loop: fade out (`DoubleAnimation` opacity→0, 1000ms) → reposition → load → compose
  (`Border{BorderBrush=accent}` + `DropShadowEffect` + `RotateTransform`) → fade in →
  delay `base ± variance%` (min 2s). Startup stagger `index*1500ms`.
- Set `RenderOptions.BitmapScalingMode=HighQuality`, `EdgeMode=Unspecified` for AA.
- **Acceptance:** on the primary monitor, ~4 images fade in scattered/tilted with palette
  borders + shadows, each swapping on its own randomized timer; visually matches the Android
  feel. Endless via pool refill.

### Phase 4 — Splash / loading overlay
- Bundle `Assets/splash_{female,male}.jpg` (Resource). Grayscale via `FormatConvertedBitmap`
  (Gray32) — mirrors `setupSplashScreen` ([:133-157](../StashScreensaver/app/src/main/java/com/stash/screensaver/ScreensaverService.kt#L133-L157)).
- Per-window overlay: dimmed splash + progress + "Loading images…"; enforce
  `MIN_SPLASH_TIME_MS` (5s); fade out (1500ms) once first layout is planned.
- **Acceptance:** every monitor shows the loading card for ≥5s, then cross-fades into the
  collage.

### Phase 5 — Config UI (`/c`)
- `ConfigWindow` reproduces `SettingsActivity` fields (server/port, counts, timing, orientation,
  bg color + custom hex, tags/studios, child studios) + **Test Connection** (ports
  `MainActivity.testStashConnection`).
- **Weighted-rows editor** (scope §14): add/remove rows `{ Tag|Performer|Studio, Id, Weight% }`.
- **"Preview Full Screen" button** — launches the screensaver in `/s` on demand (either
  `Process.Start(self, "/s")` or directly instantiate `ScreensaverController` fullscreen),
  exiting on input. Gives reliable one-click testing that does not depend on Windows idle
  activation — important for RDP (see §8).
- Saves via `ConfigStore`.
- **Acceptance:** open from Screen Saver Settings, edit + save round-trips to `config.json`;
  Test Connection reports success/failure; weighted rows persist; Preview Full Screen runs
  the live collage and dismisses on input.

### Phase 6 — Multi-monitor + weighted pool
- `ScreensaverController` enumerates screens (`Screen.AllScreens`, cap = configurable ≤4),
  spawns one `MonitorWindow` each at physical bounds, each with its own `LayoutPlanner` pass
  and slot timers, all sharing one `ImagePool` (+ dedup set).
- `PoolComposer`: run one random sub-query per weighted criterion with global constraints
  injected, union + dedup by id, top-up if weights sum <100%; feed `ImagePool` on every batch.
- Add `performers` filter support to `StashClient`.
- **Acceptance:** 1–4 monitors each run independent scatter/timing with no image shown twice
  at once; mixed-DPI monitors render sharp; weighted proportions visibly track targets.

### Phase 7 — Package & polish
- Publish profile (self-contained single-file), `.exe→.scr` rename step, README (build +
  install + TV-style setup), icon.
- Test matrix: 1/2/3/4 monitors, mixed DPI/resolution, server-unreachable path, empty
  weighted set, weights summing <100% and >100%.
- **Acceptance:** a single `.scr` installs and runs on a clean Windows PC with no .NET install.

---

## 5. Key Port Sketches

**ImageSlot cycle (heart of the feel):**
```csharp
async Task RunAsync(ImageData? first, CancellationToken ct)
{
    if (Index > 0) await Task.Delay(Index * 1500, ct);        // startup stagger
    var current = first; var isFirst = true;
    while (!ct.IsCancellationRequested)
    {
        current ??= _pool.GetNext();                          // dedup-aware
        if (current is null) { await Task.Delay(2000, ct); continue; }
        RectI rect = isFirst ? _planner.Current(Index)
                             : await FadeOutThenReposition(current);   // 1000ms fade
        var bmp = await _image.LoadAsync(current.Url, rect.Width, rect.Height);
        Compose(bmp, _palette.BorderColor(bmp), rect, RandomTilt());  // border+shadow+rotate
        FadeIn(1000);
        isFirst = false; current = null;
        await Task.Delay(NextDelayMs(), ct);                  // base ± variance%, min 2000
    }
}
```

**PoolComposer (weighted, quota model):**
```csharp
async Task<List<ImageData>> ComposeAsync(int poolSize, IReadOnlyList<WeightedCriterion> rows)
{
    var byId = new Dictionary<string, ImageData>();
    foreach (var r in rows) {
        int take = (int)Math.Ceiling(r.WeightPercent / 100.0 * poolSize);
        foreach (var img in await _stash.FindByCriterionAsync(r, take))   // globals injected
            byId[img.Id] = img;
    }
    if (byId.Count < poolSize)                                            // top-up if <100%
        foreach (var img in await _stash.FindGeneralAsync(poolSize - byId.Count))
            byId.TryAdd(img.Id, img);
    return byId.Values.OrderBy(_ => _rng.Next()).ToList();                // shuffle
}
```

---

## 5a. Field notes (verified against the live server, Phase 1)

- **Library size ~49.9M images** → `sort: "random"` costs **~15–20s per query**. No API key
  required; cleartext HTTP works. Consequences:
  - Startup splash must tolerate a ~20s initial fetch (it already waits on it).
  - Background refills are slow but off-thread; a 250-image batch gives ample runway
    (~250 ÷ 16 slots × 30s ≈ 8 min) so a 20s refill lands comfortably.
- **Refill threshold must scale with total slots.** Android used `queue < displayCount*3` for
  one screen. The shared pool feeds all monitors, so construct `ImagePool` with the effective
  slot count = `displayCount × activeMonitors` (Phase 6 wiring), or refills fire too late.

## 6. Constants (must match Android — from scope §7/§8)

`FADE_MS=1000` · `MIN_SPLASH_TIME_MS=5000` · border 3dp palette-derived · initial tilt ±8° ·
reposition tilt ±12° · coverage 0.75→0.20 step .05 · hero 20% @1.1–1.5× (else .85–1.25×) ·
overlap penalty ×30 · attempts 400 initial / 150 reposition · slot stagger index×1500ms ·
base refresh 30s ± variance 20%, min 2s · refill when `queue < displayCount*3`.

---

## 7. Definition of Done (first runnable milestone)

Phases 0–3 on a single monitor: a registered `.scr` that, on idle, fades up a scattered,
tilted, palette-bordered, shadowed collage of live Stash images that cycle on independent
randomized timers and refill endlessly — indistinguishable in feel from the Android app.
Multi-monitor, weighting, splash, and config UI layer on top without touching that core.

---

## 8. Remote Desktop (RDP) behavior & testing

The screensaver **can** be previewed/tested over an RDP session, with one caveat about scope.

- **Preview card (`/p`)** — renders fine over RDP; it's ordinary child-window rendering that
  RDP transmits like any control.
- **Fullscreen (`/s`)** — runs inside the RDP session and displays on the RDP client. WPF
  drops to **software rendering** over RDP (no GPU), so fades, `DropShadowEffect`, and
  rotation all still render — just less smooth than local. Fine for look/behavior testing.
- **What you see = the RDP session's display config, not the host's physical monitors.**
  Screen enumeration returns the remote session's virtual display(s):
  - Single-monitor RDP → one monitor's worth of the collage.
  - RDP **multimon** (`mstsc /multimon` / "Use all my monitors") → can present multiple
    displays; the only way to exercise the up-to-4-monitor path remotely.
  - It is **not** a faithful preview of the physical 4-monitor wall — view on the machine
    itself for that.
- **Do not rely on idle auto-activation over RDP** — Windows/GPO/RDP-client idle handling is
  inconsistent. Use the **Preview Full Screen** button (Phase 5) to launch `/s` on demand.

No RDP-specific code is required; the Preview Full Screen affordance is the only accommodation.
