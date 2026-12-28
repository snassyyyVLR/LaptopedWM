# LaptopedWM

### Turn Alt+Tab on your Windows laptop into an infinite, zoomable canvas.

**Three-finger swipe** (or Alt+Tab) spreads your open windows across a live, zoomable canvas.
Pick one, zoom in, rearrange, annotate, or park it for later.

![15-second demo: open the canvas, zoom, and pick a window](docs/demo.gif)

[![Download for Windows](https://img.shields.io/badge/Download-Windows%20installer-2f81f7?style=for-the-badge)](https://github.com/snassyyyVLR/LaptopedWM/releases/latest)

Windows 10/11 · Free · Open source

## Before you install

- **It is free and unsigned.** There is no paid code-signing certificate, so Windows SmartScreen
  may show *"Windows protected your PC"*. Click **More info → Run anyway**, or check the
  `SHA256SUMS.txt` on the release page.
- **It runs as administrator.** That is required to switch to elevated windows and see
  Alt+Tab / touchpad input over them. Apps, files and links you open from the canvas are launched
  through your normal Windows shell, **not** elevated.
- **It asks before changing touchpad settings.** On first run you choose whether LaptopedWM may
  temporarily turn off Windows' three-finger slide and four-finger tap while it runs. Your
  original settings are saved and restored when it exits. Decline and it leaves Windows alone.
- **Idea credit:** the canvas window-switcher/sidebar concept comes from
  [PrinceWM](https://github.com/Ravestars/PrinceWM); LaptopedWM is an independent codebase. Laptop and
  touchpad features are inspired by [driftwm](https://github.com/malbiruk/driftwm).

## What it does

- **One canvas for every window.** Open with a three-finger swipe or Alt+Tab. You get live
  previews of your open windows instead of a tiny icon strip.
- **Zoom and pan.** Pinch or Ctrl+wheel zooms up to 800%, two-finger scroll or drag pans, and a
  short swipe jumps to the nearest window.
- **Arrange things.** Drag tiles around, scroll at the screen edge while dragging, or resize the
  real window by dragging a tile's edge or corner.
- **Pick a window.** Click a tile (or press Enter) and it fades straight back into the real app.
- **Park windows.** Right-click a tile → **Suspend** closes the app and leaves a stand-in in its
  place. Click it to reopen the app there later.
- **Bookmarks and workspaces.** Save up to four views on the `★` bar, or group windows into
  workspaces with coloured links.
- **Optional extras.** Pin screenshots/notes, draw on the canvas, or turn on canvas widgets
  (clock & battery, media controls, checklists, quick launch) in Settings.
- **Other virtual desktops** appear as a small shelf on the right; pick a window and press Enter
  to switch desktop and activate it.
- **Light on your laptop.** The overlay only redraws when something changes. With battery saver
  on, idle GPU use is ~3% on a 1080p laptop (see [Performance notes](#performance-notes)).
- **Multi-monitor aware.** The canvas opens on the monitor with your active window, uses that
  monitor's taskbar safe area, and recovers if displays change or a monitor is unplugged.

![LaptopedWM overview showing live previews of five windows on a canvas](docs/screenshot-overview.png)

## Install

1. Open the [latest release](https://github.com/snassyyyVLR/LaptopedWM/releases/latest).
2. Download **`LaptopedWMSetup.exe`** and run it (it installs per-machine to Program Files).
3. Launch **LaptopedWM** from the Start menu or the desktop shortcut. Accept the first-run
   touchpad prompt if you want the three-finger gestures.
4. Swipe up with three fingers — or press **Alt+Tab** — to open the canvas.

Prefer a portable copy? The release also has `LaptopedWM-vX.Y.Z-win-x64.zip`. Portable copies
outside Program Files do **not** self-update; use the tray → **Check for updates…** to open the
release page instead.

## Using it

| Do this | Result |
| --- | --- |
| Three-finger drag | Pan the canvas freely (anywhere, also over an app window) |
| Two-finger scroll | Pan the canvas when the pointer is over the canvas; over an app window the app scrolls itself |
| Four-finger swipe left / right / up / down | Select the nearest window tile in that direction on the canvas (wraps at the edges) |
| Alt+Tab / Alt+Shift+Tab | Open the canvas / move to the nearest tile to the right / left |
| Win+Arrow or Ctrl+Win+Arrow | Select the nearest window tile in that direction on the canvas |
| Three-finger pinch | Zoom at the pointer |
| Three-finger tap | Centre the selected window |
| Pinch / Ctrl + wheel | Zoom at the pointer |
| Click a tile / Enter | Switch to that window |
| Right-click a tile | Suspend, minimize, close, snap, bookmark |
| Drag a tile edge or corner | Resize the real window |
| Right-click empty canvas | Add a widget, bookmark the view, paint |

`?` opens the full in-canvas gesture sheet any time. The first time you open the canvas, a short
interactive tutorial shows dragging, panning and switching.

**Settings → Customize → Performance** has the useful laptop controls:

- **Battery saver** cuts live previews to 10 fps; **auto-enable on battery** is on by default.
- **Pause captures for fullscreen apps** is on by default; turn it off to keep live previews over
  a fullscreen game or video.
- **Full-frame-rate apps** lets you add an app (e.g. `vlc`, `mpv`, `chrome`) to keep it at 60 fps
  and full resolution, never paused when fullscreen.
- **Canvas shader background** animates the LaptopedUI ink-marble wallpaper on the canvas. The
  animation pauses to a static snapshot while an app window has focus, resumes when you return to
  the canvas, and stops completely while a fullscreen game or video is in front.

## A question for you

**Does the three-finger swipe work on your laptop?** If it doesn't, open an issue with your laptop
and touchpad model and attach `%APPDATA%\LaptopedWM\LaptopedWM.log` from right after the problem.
That is the fastest way to improve gesture compatibility across laptops. Bug reports and feature
requests both have templates in the issue picker.

Security problems: please do not open a public issue — use
[private vulnerability reporting](https://github.com/snassyyyVLR/LaptopedWM/security/advisories/new)
or see [SECURITY.md](SECURITY.md).

## Performance notes

Measured on a 1920×1080 laptop with the overlay open and several live windows:

- v1.9.2 → v1.9.3: idle capture + rendering GPU dropped from ~22% to ~6% in battery saver
  (render-on-demand, capture throttling at the Windows Graphics Capture source, cached wallpaper
  blur, bitmap-brush tiles).
- v1.9.4: idle GPU with battery saver dropped further to **~3.3%** and CPU from ~16% to ~12% of
  one core (cached static background: wallpaper + tint + dot grid, 10 Hz idle loop in battery
  saver, hover feedback rendered on demand, full-rate apps only render on new frames).
- Hidden, the overlay releases every capture session, frame pool and transient cache; only the
  tray icon and input hooks stay resident.
- v1.12.0: a static snapshot replaces the animated canvas shader while an app window is focused,
  and a fullscreen game pauses all window captures, shader animation and the render cadence
  (10 Hz loop, no presets/captures running) so the game keeps the GPU.
- Portable copies outside Program Files never self-update. Installed builds verify the download's
  SHA-256, stage it in an admin-only ACL-protected directory, replace the exe with rollback on
  startup failure, and run the update helper separately from normal app launches.

## Troubleshooting

- **SmartScreen blocks the installer** — click *More info → Run anyway*. The build is unsigned.
- **Gesture does nothing** — first-run consent must be accepted, then check
  Settings → Customize → Trackpad → **Enable precision touchpad gestures** and **Take over
  Windows 3-finger swipes**. Windows 11 24H2+ is required for the global controller (pinch/tap
  gestures); Raw Input swipes work on Windows 10/11 Precision Touchpads.
- **Windows gestures still appear** — Explorer caches its gesture panel until the shell refreshes;
  LaptopedWM closes Task View/Switcher with Escape when it can, but a sign-out or Explorer restart
  applies the setting immediately.
- **A window preview is frozen** — the foreground app was fullscreen when the overlay opened, or
  it is in the excluded/paused set. See **Pause captures for fullscreen apps** and
  **Full-frame-rate apps**.
- **Everything still looks tiny on a 150% monitor** — the canvas intentionally draws in physical
  pixels so live previews line up with real windows; Windows text scaling is not applied inside the
  canvas yet.

## Technical details

<details>
<summary>Architecture, building and release pipeline</summary>

- C#, .NET 9, WinForms host, Direct3D 11 + DXGI + Direct2D via Vortice.Windows.
- Live previews use Windows Graphics Capture with source-side throttling (`MinUpdateInterval`),
  black-frame probe budget and optional preview downscaling.
- Trackpad: `Native/AltTabHook.cs`, `Native/TouchpadRawInput.cs`,
  `Native/TouchpadGestures.cs`, `Native/SystemTouchpadSettings.cs` (backup/restore of
  `ThreeFingerSlideEnabled` / `FourFingerSlideEnabled` / `FourFingerTapEnabled`, with live
  shell-cache refresh and a watchdog process that restores them even if the app is killed).
- Persistence: `Core/AtomicFile.cs` writes temp file → atomic replace → `.bak`; every store falls
  back to its `.bak` if the live file is missing. Theme settings live in
  `%APPDATA%\LaptopedWM\theme.json`.
- Updates: `Core/UpdateChecker.cs` + `Core/UpdateInstaller.cs` verify SHA-256, download into
  `%ProgramData%\LaptopedWM\updates` (explicit admin-only ACL, reparse-point checks), and roll
  back automatically if the new build fails to start. Portable copies outside Program Files get
  the release page instead of self-update.
- App launches go through `Core/ShellLauncher.cs` (the desktop shell's
  `IShellDispatch2.ShellExecute`) so children start unelevated. Suspended elevated apps are
  remembered and reopened with the `runas` verb through the shell.
- Build locally with the .NET 9 SDK:

  ```powershell
  dotnet build LaptopedWM.csproj -c Release
  dotnet test Tests\LaptopedWM.Tests.csproj -c Release
  .\scripts\release.ps1 -Version 1.12.1
  ```

  The release script publishes a self-contained single-file win-x64 exe, optionally code-signs
  (set `SIGN_PFX_PATH` + `SIGN_PFX_PASSWORD` or `SIGN_CERT_THUMBPRINT`; never self-signed),
  builds the Inno Setup installer, and writes `dist\SHA256SUMS.txt`.
- `Core/Log.cs` keeps a rotating log (2 MB × 2) at `%APPDATA%\LaptopedWM\LaptopedWM.log`.
- CI: `.github/workflows/ci.yml` (push/PR build + tests) and `release.yml` (tagged releases).

</details>

## Credits & license

- Canvas window-switcher and sidebar concept from [Ravestars/PrinceWM](https://github.com/Ravestars/PrinceWM) (credit for the idea and sidebar); the LaptopedWM code is its own.
- Trackpad and navigation inspiration from [malbiruk/driftwm](https://github.com/malbiruk/driftwm)
  (GPL-3.0-or-later; no driftwm source code is included here).
- Precision Touchpad Raw Input frame parsing and three-finger swipe recognition adapted from
  [The-Rustceeans/WinRust](https://github.com/The-Rustceeans/WinRust) (MIT OR Apache-2.0).
- Maintained at [snassyyyVLR/LaptopedWM](https://github.com/snassyyyVLR/LaptopedWM); see
  [LICENSE](LICENSE).
