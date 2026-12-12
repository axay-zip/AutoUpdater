# Metro / WinUI design guidelines

The UI follows a Metro-inspired take on modern Windows (Fluent) design: Mica, quiet cards, one accent colour
per summary, typographic hierarchy, minimal chrome. The files in `docs/preview/` are earlier full-bleed tile mockups.

## Principles

1. **Clarity first** – a status is always a sentence, never a bare code. Codes are secondary details.
2. **Inline, not modal** – failure reasons and manual steps open in the remediation drawer next to the list,
   so users can follow steps while the app stays open. Dialogs are used only to confirm a restart.
3. **One accent per card** – summary tiles are neutral panels with a coloured bar and a coloured numeral. The same palette marks apps, drivers, health, BIOS and security.
4. **Big targets on small screens** – handheld layout uses ≥ 48 px targets and 15–17 px body text.

## Tokens (`src/App.UI/Styles/Metro.xaml`)

| Token | Value | Use |
|---|---|---|
| MetroBlue | `#0A64C8` | Apps tile |
| MetroOrange | `#D9620F` | Drivers tile |
| MetroGreen | `#13883B` | System health tile |
| MetroPurple | `#6B3FB5` | BIOS tile |
| MetroTeal | `#007A7A` | Guest tools / controller tile |
| Slate | `#3B4A5C` | Battery tile |
| PanelBrush | `#2A2A2F` | Cards / panels |
| SubtleText / DimText | `#A9A9B3` / `#7C7C86` | Secondary / tertiary text |
| Accent | system accent (`AccentButtonStyle`, `AccentTextFillColorPrimaryBrush`) | Primary action, step numbers |

Source badges: winget (blue), msstore/MSIX (purple), Registry (amber), choco (green), scoop (violet), Windows Update (cyan).

## Themes

Settings › Appearance offers **System** (default, follows Windows), **Light** and **Dark**. The theme is set on the
window's root element and applies immediately. Neutral surfaces/text use theme dictionaries in `Metro.xaml`
(`PanelBrush`, `CardStrokeBrush`, `SubtleTextBrush`, `DimTextBrush`, `InsetBrush`, `StepBackgroundBrush`) and must
be referenced with `{ThemeResource}`. Metro tile colours are identical in both themes. Status colours use mid-tones
readable on both backgrounds. Caption buttons are recoloured on every theme change.

## Typography

* Page titles: Segoe UI Variable Display, 24 px semibold.
* Tile labels: 13 px semibold, uppercase, wide letter spacing.
* Tile numerals: Segoe UI Variable Display semibold, 52 px (42 VM / 60 handheld), drawn in the tile's accent colour.
* Versions and codes: Cascadia Mono / Consolas 12 px.
* Icons: Segoe Fluent Icons (Windows 11) with Segoe MDL2 Assets fallback on Windows 10 (system fonts, not bundled).

## Components

* **Metro tile** (`MetroTileButtonStyle`): a `Button` so it is focusable by keyboard/gamepad. The card uses
  `PanelBrush`, a 12 px corner and a 5 px accent bar (the button `Background`). A watermark glyph sits behind
  the label, the accent-coloured value and the footer.
* **Scan status**: one line under the dashboard title (Apps, Drivers, Hardware, Windows Update) while a scan runs.
  The hardware strip stays pinned to the bottom on desktop and laptop. Handheld and VM do not show that strip.
* **Update row** (`Controls/UpdateRowView`): checkbox, app icon (initials until a Registry `DisplayIcon` loads),
  name, source badge, publisher, then `current → available` on its own line. Status is a pill on the right, with
  a progress bar only while an install is running.
* **Title bar**: app name and version only (`AppVersionInfo`). Profile, standard-user/administrator, dry-run and
  battery sit in a chip row on the dashboard. The profile chip still opens the diagnostic override.
* **Remediation drawer** (`Controls/RemediationPanel`): red cause card (title + explanation), category/code/source,
  "FIX IT MANUALLY" numbered steps, safe links (https, ms-settings, ms-windows-store only), a main action labelled
  "Update now" / "Install driver" (only "Retry update" / "Retry install" after a failure; hidden while queued,
  updating or done), Retry with installer window (failures only) and Copy diagnostics.
* **Select all**: tri-state checkbox over the rows that can be updated. Ticking individual rows makes it partly
  checked; clicking a partly checked box selects everything (File Explorer behaviour).

## Accessibility

* Every tile/button has an accessible name; status is conveyed by text as well as colour.
* Keyboard: Tab / arrow keys, F5 scan, Ctrl+PgUp/PgDn sections. Gamepad: A/B/X/Y/LB/RB + D-pad.
* High-contrast themes are handled by WinUI theme resources for standard controls. Accent numerals sit on the
  neutral card; status pills repeat the status in text, not colour alone.
* Text scales with Windows text-size settings; layouts were designed for 125–200 % scaling.
