# LaptopedWM

A laptop / trackpad-focused fork of [Ravestars/PrinceWM](https://github.com/Ravestars/PrinceWM),
with navigation features inspired by [malbiruk/driftwm](https://github.com/malbiruk/driftwm).

LaptopedWM is an infinite-canvas tab switcher that replaces native Alt+Tab on Windows. Press
Alt+Tab (or use a three-finger swipe) to spread your open windows across the canvas as live tiled
previews, then switch, stack, arrange, annotate, and snap them however you want.

## Features

- **Infinite canvas.** Drag any tile to rearrange it manually (releasing snaps it to the nearest
  non-overlapping spot); drag empty canvas, two-finger scroll, pinch, and flick through live
  previews of every window.
- **Resize real windows.** Drag a tile's edge or corner to resize the actual window and its tile
  live (resize-arrow cursors, minimum-size clamp); dragging the tile body still moves the tile.
- **Edge panning.** Hold a dragged tile at the screen edge and the canvas scrolls with it.
- **Adaptive pan.** A short drag or two-finger scroll jumps to the nearest window in that
  direction; a longer gesture pans the canvas.
- **Zoom past 100%.** Zoom up to 800% for detail work; live previews switch to full capture
  resolution while zoomed in.
- **Suspend / stand-ins.** Right-click a tile and choose **Suspend** to close the app and leave a
  stand-in at the same canvas spot; click the stand-in to reopen the app there, or right-click to
  remove it. Stand-ins are saved per virtual desktop.
- **Real MRU ordering.** Alt+Tab cycles through open windows in real most-recently-used order.
- **Seamless switching.** The chosen preview fades away smoothly into the real window.
- **App stacks and drill-down.** Windows of the same app form a tile; click the tile to unfold its windows.
- **Pinboard mode.** Paste any image or stickies from the clipboard onto the canvas; each pinned
  note/image belongs to the virtual desktop it was created on.
- **Canvas widgets (opt-in).** Clock & battery, now-playing media controls, checklists, and quick-launch lists (with real app icons) on the canvas. Content scales as you resize, drag to move, resize from the bottom-right grip (the cursor changes to a resize arrow); saved per desktop.
- **Paint mode.** Draw freely on the canvas.
- **Live editing.** Edit colors, grid, tile style, glow, animations, background, wallpaper, etc.
- **Drag to tile (beta).** With **Drag-to-tile windows** enabled in Settings, drop one window's
  tile onto another to snap the real windows side-by-side.
- **Laptop / Precision Touchpad support.** Gesture takeover, wheel pan/zoom, pinch zoom, momentum, and per-gesture toggles.
- **Configurable shortcuts.** Rebind every in-canvas shortcut (overview, home, zoom, bookmarks, screenshot, etc.) in Settings → Hotkeys.
- **driftwm-inspired view navigation.** Home/overview toggles, bookmark bar + bookmarks 1–4,
  directional focus, and trackpad pinch/swipe gestures.
- **Adaptive preview quality.** Downscale live previews above a configurable app count, optional
  battery saver (manual or automatic on battery) with a top-left "Battery saver Active" badge,
  optional fullscreen capture pause, and per-app full-frame-rate exceptions (60 fps, full
  resolution, never paused by a fullscreen app).
- **Other virtual desktops on the canvas.** Windows on other virtual desktops appear in labelled
  groups to the right of the current canvas; select one and press Enter to switch desktop and
  activate it.
- **Built-in auto-update.** Checks GitHub Releases, verifies SHA-256, shows release notes, can
  skip a version, and rolls back to the previous exe if the new build fails to start. The prompt
  is brought to the foreground even when the canvas is hidden; the tray menu has **Check for
  updates…**.
- **Reliable exit and upgrades.** Tray **Exit** hides the overlay first, restores touchpad
  settings, saves state, and terminates the process immediately, releasing the single-instance
  lock. The installer stops any running installed or portable `LaptopedWM.exe` before replacing
  the files and launching the new copy.
- **First-run tutorial.** The first time the overlay is used, a short interactive tutorial walks
  through dragging a tile, panning, switching windows, and closing/reopening the canvas (with a
  **Skip tutorial** button). Press `?` any time for the gesture cheatsheet.
- **Bookmark bar.** Saved views appear as clickable `★ 1`–`★ 4` chips at the top of the overlay;
  `+ Bookmark` saves the current view. Right-click anywhere on the canvas or a tile and choose
  **Bookmark this view** to add one without remembering a shortcut.

## Trackpad & laptop support

### Precision Touchpad gestures

| Input | Action | Notes |
| --- | --- | --- |
| Three-finger swipe left / right | Open LaptopedWM, then cycle cards; lift to switch | Replaces Windows' own Alt-Tab / Explorer task switcher. While LaptopedWM runs it takes over Windows' 3-finger slides so the native switcher cannot overlap. |
| Three-finger swipe up | Open LaptopedWM in overview if closed; toggle overview if open | Replaces the shell's Task View when closed; Task View is dismissed if it still appears. |
| Three-finger swipe down | Home toggle while the overlay is open; Show Desktop while closed | Show Desktop is re-sent by LaptopedWM while the Windows gesture is taken over. |
| Three-finger tap | Center the selected window | While the overlay is open; Windows 11 24H2+. |
| Three-finger pinch | Zoom at the pointer | While the overlay is open; Windows 11 24H2+. |
| Four-finger swipe up / down | Open LaptopedWM in overview if closed | While open, the Windows 11 24H2+ controller handles four-finger focus/pinch instead. |
| Four-finger swipe left / right | Focus the nearest window while the overlay is open | When closed, left/right stay Windows' virtual-desktop switch. |
| Four-finger pinch in | Toggle overview (zoom-to-fit) | While the overlay is open; Windows 11 24H2+. |
| Four-finger pinch out | Toggle home (fit view ↔ remembered view) | While the overlay is open; Windows 11 24H2+. |
| Four-finger tap | Open overview if closed; toggle overview if open | While closed this uses Raw Input; while open this uses the Windows 11 24H2+ controller. |
| Two-finger scroll | Pan the canvas | Horizontal and vertical; includes short momentum coast. |
| Pinch / Ctrl + wheel | Zoom at the pointer | Windows sends two-finger pinch as Ctrl+wheel. |
| Mouse wheel | Pan vertically | Enable **Mouse wheel zooms** in Settings → Customize → Trackpad to restore wheel-only zooming. |
| Tilt wheel | Pan horizontally | Most mice/touchpads expose horizontal scroll as a tilt wheel. |

> **Windows 11 24H2 (build 26100) or newer** is required for the global touchpad gesture
> controller (three-finger pinch/tap, four-finger swipe/pinch/tap). Three-finger horizontal,
> vertical, and four-finger swipe/tap recognition use Raw Input and work on Windows 10/11
> Precision Touchpads. On unsupported hardware or older Windows, the app still works with wheel
> panning, Ctrl+wheel zooming, and the keyboard shortcuts below.

### Taking over Windows' gesture panel

Windows normally runs its own 3-finger "Switch apps" / "Show desktop" gesture in Explorer and
opens the notification center on a 4-finger tap, which would overlap LaptopedWM. While
LaptopedWM runs (and **Take over Windows 3-finger swipes** is enabled, the default), it:

- backs up your current `ThreeFingerSlideEnabled` and `FourFingerTapEnabled` values under
  `%APPDATA%\LaptopedWM\touchpad-gesture-backup.txt`;
- sets both to `0` while running — disabling Windows' own 3-finger slides **and** the 4-finger
  tap notification center so they cannot open over LaptopedWM's gestures;
- notifies the Windows 11 25H2 shell settings cache so the change applies immediately (on older
  builds the registry values take effect after Explorer restarts/sign-in);
- restores your original values and deletes the backup when LaptopedWM exits or the setting is
  turned off.

LaptopedWM's Raw Input tracker handles 3-finger swipes for as long as takeover is active, even
with the Windows value at `0` — so disabling the Windows gesture no longer disables
LaptopedWM's. Until the shell applies the change, the app still closes Explorer's switcher/Task
View with Escape whenever it appears over the overlay. If you want Windows' native 3-finger
gestures back while LaptopedWM is running, turn off **Take over Windows 3-finger swipes** in
Settings → Customize → Trackpad.

### Bookmarks & view navigation

- **Bookmark bar (top-left of the overlay):** saved bookmarks appear as window-preview cards
  with the app title and a small slot badge. Preview cards use the live captured bitmap (or a
  saved snapshot / app icon for an app on another desktop). Click a card to jump there;
  right-click it to go there, overwrite it with the current view, or remove it. The
  **Bookmark view** card at the end opens the save menu for slots 1–4.
- **Right-click a tile or empty canvas → Bookmark this view** → choose slot 1–4.
- **Keyboard:** `Shift+1`–`Shift+4` saves the current view; `1`–`4` jumps to that bookmark
  (the current zoom is kept; all in-canvas shortcuts are rebindable in Settings → Hotkeys). A bookmark also focuses the tile that was selected when it was
  saved (or the nearest tile if that app is gone), so you can step through `1` `2` `3` `4` and
  press `Enter` to open the selected app right away. If the bookmarked app is on another virtual
  desktop, jumping to the bookmark selects it as a pending cross-desktop target and `Enter`
  switches to that desktop in the shortest direction (reading Windows' virtual-desktop order and
  polling `IVirtualDesktopManager.IsWindowOnCurrentVirtualDesktop`, usually well under a second)
  and activates the app.
  `Home`/`H` toggles home, `W` toggles overview.
- Bookmarks and their focused tile are stored in `%APPDATA%\LaptopedWM\viewstate.json`.

### Other virtual desktops

Windows on other virtual desktops are enumerated through `IVirtualDesktopManager` and shown as
compact preview tiles in labelled `Desktop N` groups to the right of the current canvas. Select
a tile (arrow keys or click) and press `Enter` — LaptopedWM switches to that desktop, waits for
the window to become current, and activates it. Tile positions are saved per virtual desktop, so
the same app open on two desktops keeps independent positions. Bookmarks remember the desktop
they were saved on: jumping to a bookmark for another desktop focuses that desktop's preview in
the shelf group instead of applying the other desktop's canvas coordinates; press `Enter` on the
preview to switch there. On the same desktop, jumping to a bookmark restores its saved canvas
view relative to the bookmarked tile, so if that tile is moved the bookmark follows it instead of
returning to stale coordinates; bookmarks saved from a shelf preview center the tile instead of
reusing shelf coordinates.
Windows on a non-current desktop are cloaked by DWM, so Windows
Graphics Capture cannot stream them live; snapshots are stored per desktop + app (so the same app
on two desktops never shows the other window's preview), then the app icon and title when no
snapshot exists. Snapshots refresh for a window whenever it becomes foreground, including after
a virtual-desktop switch. Move a window to the current desktop once and it will have a fresh
snapshot the next time you leave it behind. Bookmark preview cards use a fully-readied live
frame, or the stored per-desktop snapshot while a capture is warming up/rebuilding, so they do
not flash black.

### In-overlay keyboard shortcuts

All of these defaults can be changed in **Settings (the arrow tab in the overlay) → Hotkeys**.
The legacy alternate keys (`Home`, `M`, `Z`, numpad `+`/`-`/`0`/digits) keep working only while
the primary binding is still at its default.

**Mouse:** drag a tile to move it; on release it settles into the nearest free spot so tiles do
not overlap. Drag a tile's edge or corner to resize the real window; Ctrl+drag snaps to the grid.
Drop a tile squarely onto another tile to swap their positions. Hold `Ctrl` while
dragging to snap to the 40-unit grid and to show/use alignment guides against other tiles' edges
and centers. Hold `Shift` while dragging to move a connected cluster together (`Alt+drag` and
`middle-drag` still work too). Right-click a tile for **Snap to grid**, or right-click empty
canvas for **Snap all tiles to grid**. `Ctrl+Z` undoes a move and `Ctrl+Y` / `Ctrl+Shift+Z`
redoes it. Click a tile to switch to it. Drag empty canvas to pan.

| Key | Action |
| --- | --- |
| `W` | Toggle overview (zoom-to-fit) |
| `Home` / `H` | Toggle home view |
| `1`–`4` | Jump to bookmark 1–4 |
| `Shift+1`–`Shift+4` | Save the current canvas position as bookmark 1–4 |
| Arrow keys | Focus the nearest window in that direction |
| `Shift` + arrow | Nudge the selected tile |
| `+` / `-` | Zoom in / out |
| `0` / `Z` | Reset zoom |
| `M` / `F` | Focus-fill the selected window |
| `C` | Center the selected window |
| `R` | Rearrange all tiles |
| `Ctrl+Z` | Undo last tile move / snap / rearrange |
| `Ctrl+Y` / `Ctrl+Shift+Z` | Redo tile layout change |
| `Enter` / click | Switch to the selected window |
| `Esc` | Close the overlay / leave drill-down / cancel |
| `?` | Toggle the gesture cheatsheet |
| `F12` / `PrintScreen` | Save a screenshot to `Pictures\LaptopedWM` |

### Trackpad settings

**Settings (the arrow tab in the overlay) → Customize → Trackpad**:

- Enable precision touchpad gestures
- Take over Windows 3-finger swipes (recommended; also disables the 4-finger tap notification
  panel and restores your Windows settings on exit)
- Momentum after swipe / scroll
- Mouse wheel zooms (instead of panning)
- Edge panning while dragging
- Adaptive pan, with response threshold in milliseconds (100–600, default 260)
- Trackpad pan speed (50–200%)
- Trackpad zoom speed (50–200%)
- Per-gesture toggles: 3-finger swipe switcher/overview, 4-finger swipe focus/overview, 4-finger
  pinch overview/home, 4-finger tap overview, 3-finger tap center, and 3-finger pinch zoom.
  Turning a gesture off stops LaptopedWM from handling it; pair it with turning off **Take over
  Windows 3-finger swipes** if you want Windows' own gesture back.

**Settings → Customize → Performance**:
- Downscale previews when many apps are open (on by default)
- Downscale above N apps (2–30, default 8)
- Preview scale (25–100%, default 50%)
- Battery saver (10 fps previews) — manual on/off; shows **Battery saver Active** at the top-left
  of the overlay while active
- Enable battery saver automatically on battery — opt-in auto mode (on by default); activates
  battery saver whenever Windows reports battery power
- Pause captures for fullscreen apps (on by default) — turn off to keep live previews when the
  overlay opens over a fullscreen game or video
- Full-frame-rate apps — add an executable (for example `vlc`, `mpv`, or `chrome`) to run its
  preview at 60 fps and full resolution, bypassing preview downscaling, battery-saver throttling,
  and the fullscreen capture pause.

**Settings → Customize → System** also has **Create desktop shortcut**, which creates (or
refreshes) `LaptopedWM.lnk` on your Desktop.

### Canvas widgets

Widgets are off by default. Enable **Settings → Customize → Layout → Enable canvas widgets
(opt-in)**, then right-click an empty spot on the canvas and choose **Add widget**.

- **Clock & battery** — live clock, date, and battery percentage with a charge bar.
- **Media** — now-playing title/artist from the Windows media session, with previous /
  play-pause / next buttons.
- **Checklist** — click a row to tick it off; right-click the widget to edit items (`[x] text`
  for done items) or clear completed ones.
- **Quick launch** — click a row to launch that app; right-click to add the selected tile's app,
  browse for an app/shortcut, or clear the list.

Drag a widget's header (or body) to move it, drag the bottom-right corner grip to resize it —
the content scales live with the widget — and use the top-right × to remove it. The cursor changes
to a resize arrow over the grip. Widgets and pinned notes/images are saved per virtual desktop in
`%APPDATA%\LaptopedWM\widgets.json` and `pins.json`. Right-click a widget for **Lock in place**
and **Reset size**.

### Tray menu

Right-click the LaptopedWM tray icon:

- **Check for updates…** — checks GitHub Releases immediately, even if automatic notifications
  were previously disabled.
- **Settings…** — opens the overlay's settings panel directly from the tray.
- **Exit** — hides the overlay and settings, restores touchpad settings, saves state, and
  terminates the process immediately so the single-instance lock is released and the app can be
  launched again right away.

### Performance notes

- While the overlay is hidden, every Windows Graphics Capture session/frame pool is released
  (including on Windows 11), scratch textures and the snapshot cache are freed, and only the
  tray/input hooks stay resident.
- While open, the overlay renders interactively at up to 60 fps (capped even on 120/144 Hz
  displays) and only renders when something changes (a new live preview frame, input, or an
  animation), with a 250 ms fallback so clocks and media still refresh.
- Idle live-window captures refresh at 30 fps instead of 60 fps, throttled at the Windows
  Graphics Capture source (`MinUpdateInterval`) as well as when sampled.
- Battery saver cuts live captures to 10 fps and displays **Battery saver Active** at the top-left
  of the overlay; it is active when manually enabled, or when the automatic-on-battery toggle is
  on and Windows reports battery power.
- If the foreground window when the overlay opens is a monitor-covering non-shell app (fullscreen
  game, exclusive fullscreen or borderless fullscreen video), live captures are paused for that
  overlay session — snapshot/icon previews are shown instead, and no background focus snapshot is
  taken for fullscreen apps. Turn off **Pause captures for fullscreen apps**, or add the app to
  **Full-frame-rate apps**, to keep capturing in that situation.
- Apps in **Full-frame-rate apps** skip the 30/10 fps throttle, the preview downscaling, and the
  fullscreen pause: their captures run at up to 60 fps and full resolution, and the overlay renders
  at 60 fps while one of them is on the canvas.
- When preview downscaling is enabled, captures above the app-count threshold render into
  smaller GPU textures (the latest full-resolution capture frame is still used for black-frame
  detection), reducing preview memory and bandwidth at the cost of some sharpness.
- The in-app updater only installs a release whose `SHA256SUMS.txt` entry matches the downloaded
  `LaptopedWM.exe`; if the checksum file is missing or does not match, it aborts and offers the
  release page instead.
- Switching to a bookmarked app on another desktop reads the Windows desktop order and moves in
  the shortest direction (`Win+Ctrl+Left/Right`), polling every 20 ms instead of walking only
  right and sleeping on fixed timeouts.
- Only one LaptopedWM instance can run at a time (a second launch exits quietly), preventing
  duplicate hooks/controllers from fighting each other.

Set `LAPTOPEDWM_TRACKPAD_DEBUG=1` before launching to write short gesture diagnostics to
`%APPDATA%\LaptopedWM\LaptopedWM.log`.

## Compiling

Requires the **.NET 9 SDK** on Windows 10/11. The Windows 11 Precision Touchpad API projection is
restored automatically from NuGet (`WindowsSdkPackageVersion 10.0.28000.87`).

```powershell
dotnet build LaptopedWM.csproj -c Release
```

Run the tests:

```powershell
dotnet test Tests\LaptopedWM.Tests.csproj -c Release
```

The application needs to run as an administrator because it hooks global input.

### Building a release

`scripts\release.ps1` publishes the self-contained single-file exe, copies the auto-updater asset
`dist\LaptopedWM.exe`, creates the win-x64 zip, builds the Inno Setup installer when ISCC is
installed, optionally Authenticode-signs both PE files, and writes `dist\SHA256SUMS.txt`:

```powershell
.\scripts\release.ps1 -Version 1.7.0
```

The same build runs automatically on pushed `v*` tags through
[`.github/workflows/release.yml`](<.github/workflows/release.yml>): it runs the tests, builds the
artifacts (plus Inno Setup), optionally signs them, uploads workflow artifacts, and creates a
**draft** GitHub release. GitHub Actions is free for public repositories. Code signing is the
part that costs money: trusted OV/EV certificates typically run roughly $200–$500/year, while
Azure Trusted Signing / Artifact Signing is about $9.99/month for 5,000 signatures (eligibility
varies by country; individual enrollment may not be available everywhere). Without signing
secrets the workflow still succeeds with unsigned artifacts and a warning.

To sign the exe and installer, point the script at a real OV/EV code-signing certificate (the
password is read only from the environment, never printed):

```powershell
$env:SIGN_PFX_PATH = 'C:\certs\laptoped-codesign.pfx'
$env:SIGN_PFX_PASSWORD = '<from your secret store>'
.\scripts\release.ps1 -Version 1.7.0 -RequireSignature
```

Alternatively set `SIGN_CERT_THUMBPRINT` for a certificate already installed in the Windows
certificate store. **A self-signed certificate does not stop SmartScreen warnings**; removing
them requires a trusted OV/EV code-signing certificate or Azure Trusted Signing, plus reputation
built over time. Without a certificate the script still builds and hashes the artifacts but
prints a prominent unsigned warning.

Release assets for the in-app updater are `LaptopedWM.exe` and `SHA256SUMS.txt` (the updater
requires a matching checksum line for the exe). The zip and installer are for manual downloads.
The running app's auto-updater checks the latest GitHub release on startup, shows release notes,
and offers Install / Skip this version / Later / Download page. The downloaded exe verifies its
SHA-256, backs up the previous exe to `LaptopedWM.exe.bak`, replaces the target with a helper,
and waits for the new instance to signal successful startup; otherwise it kills the new process
and restores the backup automatically.

## Technical details

C#, .NET 9, WinForms host. Vortice.Windows for DirectX 11 + DXGI + Direct2D.
Windows.Graphics.Capture is used for live window textures.

Laptop input adds:

- `Native/AltTabHook.cs` — low-level keyboard hook, including touchpad-injected shortcuts.
- `Native/TouchpadRawInput.cs` + `Core/TouchpadSwipeTracker.cs` — Raw Input HID contact parsing
  for three/four-finger swipes and taps (with Explorer switch-window dismissal).
- `Native/TouchpadGestures.cs` + `OverlayForm.Touchpad.cs` — Windows Precision Touchpad global
  gesture controller, wheel pan/zoom, momentum, home/overview, bookmarks, and bookmark bar.
- `Native/SystemTouchpadSettings.cs` — temporarily disables Windows' 3-finger slides (with backup,
  restore, and live Windows 11 25H2 shell-cache notification).
- `Core/UpdateChecker.cs` + `Core/UpdateInstaller.cs` — GitHub release feed, verified download,
  helper-based self-replace, and restart.
- `Core/ShortcutResolver.cs` + `Core/Theme.cs` — configurable shortcut bindings and gesture toggles.
- `Core/LayoutHistory.cs` — grid-snap helper and undo/redo layout history.
- `.github/workflows/ci.yml` + `.github/workflows/release.yml` — push/PR build+test CI and
  tested, optionally signed draft releases on `v*` tags.
- `Core/AtomicFile.cs` — temp-file + atomic replace + `.bak` writes shared by every persistent store;
  `Core/DebouncedAction.cs` coalesces rapid settings/drawing/widget saves.
- `Core/Log.cs` — rotating log (2 MB, two backups) with exception stack traces.
- `Core/DesktopShelf.cs` + `WindowScanner.ScanOtherDesktops` — cross-desktop preview groups and
  layout; `Renderer.DrawDesktopLabels` draws the group headings.
- `Core/ViewStateStore.cs` — persisted bookmark positions in `%APPDATA%\LaptopedWM\viewstate.json`.
- `Core/LegacyDataMigration.cs` — one-time copy of an existing PrinceWM `%APPDATA%` folder.

## Credits & license

- Forked from [Ravestars/PrinceWM](https://github.com/Ravestars/PrinceWM) (MIT).
- Trackpad and navigation feature inspiration from [malbiruk/driftwm](https://github.com/malbiruk/driftwm) (GPL-3.0-or-later; no driftwm source code is included here).
- Precision Touchpad Raw Input frame parsing and three-finger swipe recognition are adapted from
  [The-Rustceeans/WinRust](https://github.com/The-Rustceeans/WinRust) (MIT OR Apache-2.0).
- LaptopedWM fork: [snassyyyVLR/LaptopedWM](https://github.com/snassyyyVLR/LaptopedWM).

[PrinceWM's MIT license](LICENSE) applies to this fork.
