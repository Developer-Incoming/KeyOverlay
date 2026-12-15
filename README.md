# KeyOverlay
A low-latency, ms-accurate key overlay for rhythm games and desktop overlays.

Edit `config.ini` to configure your keymap, presets, and visual settings (changes hot-reload automatically).
[4k config.ini](https://github.com/Developer-Incoming/KeyOverlay/blob/main/config.ini)
[7k config.ini](https://gist.github.com/Developer-Incoming/3192904ee4760b140d7b0c1d89e2383c)

# [Download Link](https://github.com/developer-incoming/KeyOverlay/releases)

# Features
- **Millisecond-exact timing**: Passive Win32 RawInput (`WM_INPUT`) on Windows and dedicated high-resolution background polling on Linux/macOS with 64-bit monotonic timestamps decouple input capture from frame rendering.
- **Individual per-N-key gameplay counters**: Session and persistent `global_counts.dat` totals are automatically separated by gameplay key count (`[4K]`, `[6K]`, `[7K]`, etc.). Any legacy flat counts in `global_counts.dat` are automatically migrated into your active `NK` mode.
- **Optional CapsLock counter**: Track CapsLock presses separately in the stats footer (`capsLockCounter=yes`) without affecting your gameplay `N` key count, KPS, Peak KPS, or `NK` totals. You can also bind `CapsLock` directly as a bar lane under `[Keys]` if desired.
- **Multi-mode presets & focused shortcuts**: Define `[Keys:4K]`, `[Keys:7K]`, etc. (alongside optional `[Display:NK]`, `[Colors:NK]`, `[Size:NK]` overrides) and press `Ctrl+Tab` / `Ctrl+Shift+Tab` while the KeyOverlay window is focused to cycle presets, or `Ctrl+R` to reset the active mode's session counters and bars.
- **Responsive UI scaling**: Drag-resize the window freely or set `width` / `height` in `config.ini`. Keys, margins, bar speed, hold labels, per-key counters, and the adaptive 1- or 2-column stats footer re-layout cleanly at 1:1 sharpness without overlapping.

# config.ini properties
### General

`width` - Optional initial window width (`0` or omitted auto-calculates width from keys, margins, and `keySize`).

`height` - Sets the initial height of the window.

`keySize` - Sets the base square size of each key (excluding border).

`keyFadeTime` - Adjusts the release fade duration (normalized to 60ths of a second, FPS-independent).

`barSpeed` - Adjusts the base upward bar travel speed in pixels per second (scales proportionally with window resizing).

`backgroundColor` - Sets the background RGBA color (`R,G,B,A`).

`margin` - Base spacing between keys and window sides.

`outlineThickness` - Base thickness of each key square's border.

`fading` - `yes`/`no` - Toggles the top gradient fade over upward-scrolling bars.

`counter` - `yes`/`no` - Displays a per-key session press counter beneath each key.

`globalCounter` - `yes`/`no` - Displays each key's persistent global count beneath each key and includes the active mode's `{N}K Total` in the stats footer.

`showStatsText` - `yes`/`no` - Shows live `KPS` + `Max` Peak KPS and `{N}K Session` (plus `{N}K Total` when `globalCounter=yes`) in the bottom stats footer.

`showBarTime` - `yes`/`no` - Displays each bar's measured hold time (`4.2ms` under 10ms, rounded `24ms` at 10ms+) without colliding on fast jacks.

`capsLockCounter` - `yes`/`no` - Tracks CapsLock presses separately in the bottom stats footer (excluded from gameplay KPS, Peak KPS, and `NK` totals).

`fps` - Target render frame rate (input capture always runs independently at sub-ms / ~2000 Hz precision).

`keyMode` - Optional active preset name when using `[Keys:<Mode>]` sections (e.g. `4K`, `7K`, or `Default`).

### Keys (and `[Keys:<Mode>]`)
`key1, key2 ...` - Keys the program should track (supports SFML `Keyboard.Key` names such as `A`, `S`, `Semicolon`, `Space`, `CapsLock`, and mouse buttons prefixed with `m` such as `mLeft`, `mRight`, `mMiddle`, `mXButton1`, `mXButton2`).

### Display (and `[Display:<Mode>]`)
`key1, key2, ...` - Optional custom label text displayed inside each key square.

### Colors (and `[Colors:<Mode>]`)
`key1, key2, ...` - Optional custom RGBA color for each key (`R,G,B,A`).

### Size (and `[Size:<Mode>]`)
`key1, key2, ...` - Optional integer width multiplier (`1`, `2`, `3`, ...) for wider keys such as `Space`.

# Preview
https://github.com/user-attachments/assets/338ac2b7-cc49-4e14-b2e5-c61473d38d30

_~~yeah i'm not good at 7k but this should give a good idea of the features~~_


## Fellow Devs
For whoever's interested in contributing, I hope you look into the issue where when a session's counter is reset -- it doesn't also subtract from the global counters'.
