# Device-type flows & UI adaptation matrix

The profile is detected at launch (`DeviceProfileDetector` → `DeviceProfileClassifier`) and can be overridden
for diagnostics from the dashboard profile chip, from Settings, or with `AUTOUPDATER_PROFILE`.

## Detection rules (in order)

| Order | Rule | Result |
|---|---|---|
| 1 | SMBIOS manufacturer/model/BIOS/baseboard contains a hypervisor signature (`Microsoft Corporation` + `Virtual Machine`, `VMware`, `VirtualBox`/`innotek`, `QEMU`/`KVM`/`Standard PC (`, `Xen`, `Parallels`) | **Virtual Machine** (+ hypervisor kind) |
| 2 | Model matches a known gaming handheld (ROG Ally, Legion Go, Steam Deck codenames for Valve only, MSI Claw for MSI only, AYANEO, GPD WIN, ONEXPLAYER) | **Handheld** |
| 3 | SMBIOS chassis type 11 (Hand Held) | **Handheld** |
| 4 | Battery + touch screen + internal display ≤ 8.5″ | **Handheld** |
| 5 | Portable chassis type (8, 9, 10, 14, 30, 31, 32) | **Laptop** |
| 6 | Battery present and no desktop chassis type | **Laptop** |
| 7 | Otherwise | **Desktop** |

`HypervisorPresent` alone is **not** used: it is also true on physical hosts with Hyper-V/VBS enabled.

## Workflow matrix

| | Laptop | Desktop | Virtual Machine | Handheld |
|---|---|---|---|---|
| App updates | All sources | All sources | All sources, **prioritized** | All sources incl. vendor overlay/control-center apps |
| Driver priority (first) | Chipset/System, Wi-Fi, Bluetooth, touchpad (Mouse/HID), audio, graphics, battery/power | Chipset/System, GPU, storage/NVMe, LAN, audio | Guest integration / VM tools (Hyper-V, VMware, VirtualBox, VirtIO), display, NIC, storage | APU graphics, chipset, controller/HID, audio, Wi-Fi/Bluetooth |
| Driver install gate | AC power **and** battery ≥ minimum (default 50 %) | none | none | AC power **and** battery ≥ minimum |
| Restore point before drivers | Optional (default on) | Optional (default on) | Optional (default on) | Optional (default on) |
| BIOS advisor | Informational; AC required, BitLocker suspend, vendor tool | Informational; UPS / power-stability reminder, board revision check | **Managed by host** — no flash steps, guidance to update hypervisor/VM config | Informational; AC required, vendor app |
| Battery tile | System Info card | hidden | hidden | **Dashboard tile** |
| Banner | "Connect AC power" when on battery | Restart required (if pending) | "Running as a <hypervisor> guest" | "Connect AC power" when on battery |

## Layout rules

| | Desktop / Laptop | Virtual Machine | Handheld |
|---|---|---|---|
| Navigation | `NavigationView` Left pane (240 px) | LeftCompact (icon rail) | **Top** pane, LB/RB switch sections |
| Window | 1440×920 effective px, capped at 92 % of work area | same (variable window sizes supported) | **maximized** |
| Dashboard tiles | Neutral card, accent bar and numeral. `UniformGridLayout` min 250×150, numerals 52 px | min 220×122, numerals 42 px | min 330×176, numerals 60 px, labels/footers 15 px |
| Master/detail | List + remediation drawer fill the space under the tiles (≥1100 px side by side; drawer below the list when narrower) | same, tighter padding, list fills the window | Replaced by 3 large action buttons (≥64 px tall); lists live on the Apps/Drivers pages |
| Hardware strip | Pinned to the bottom of the dashboard (OS, CPU, memory, GPU, storage, board) | hidden | hidden |
| Input | Mouse/keyboard; F5 = scan; Ctrl+PgUp/PgDn = switch section | same | Touch + gamepad: **A** open, **B** back, **Y** update all, **X** scan, **LB/RB** sections, D-pad XY focus |
| Hit targets | WinUI defaults | WinUI defaults | ≥ 48 px (nav items, buttons) |
| DPI | Per-monitor V2; layouts verified at 100–200 % | same | same |

Adaptive mechanics: `AdaptiveTrigger` (window width) + `StateTrigger` bound to `IsHandheld` / `IsVirtualMachine`
in `DashboardPage.xaml`; tile sizes and fonts are view-model properties bound into `UniformGridLayout`.
