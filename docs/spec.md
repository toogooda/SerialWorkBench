# SerialWorkBench — High-Level Specification

## 1. Vision & Goals

**SerialWorkBench** is a modern, dark-themed Windows desktop serial terminal built on **.NET 10** for hardware and embedded developers working with **multiple microcontrollers simultaneously** (e.g., LoRa node ↔ gateway, sensor ↔ controller, master ↔ slave UART links).

Instead of juggling separate terminal windows, SerialWorkBench merges all active serial streams into a **single, color-coded, timestamped live timeline** where concurrent partial lines update character-by-character in the exact order each line began.

---

## 2. User Interface & Layout

### 2.1 Visual Style
- **Modern Dark Theme** (Windows 11 Fluent aesthetic, dark neutral surfaces, subtle borders, high-contrast color accents).
- **Monospace terminal view** (e.g., Cascadia Mono / Consolas) with configurable font size.
- **Full-line port color coding**: Each line's text (timestamp, port tag, and payload) is rendered in the port's assigned color using a curated high-contrast dark-theme palette (minimum ~7:1 contrast on dark terminal backgrounds, e.g., `#121212` / `#18181B`) so every port remains effortlessly readable.
- Clean, low-chrome workspace maximizing vertical space for serial output.
- **Receive-Only Focus**: SerialWorkBench is designed as a receive-only multi-port monitor for the planned phases (no TX/transmit bar needed for now).

### 2.2 Main Window Layout

```mermaid
flowchart LR
    subgraph Window["Main Window (Dark Fluent Theme)"]
        direction LR
        subgraph Left["Left Sidebar — Filtered COM Ports"]
            P1["[ON] ● Blue  | Gateway   | 115200 | COM4 | ⚙"]
            P2["[ON] ● Amber | Node-A    | 115200 | COM7 | ⚙"]
            P3["[OFF]● Green | Node-B    | 9600   | COM9 | ⚙"]
            FBtn["Filter Settings..."]
        end
        subgraph Right["Main Terminal Pane"]
            TB["Toolbar: Clear | Auto-Scroll | Timestamps | Search | Export"]
            LOG["10:41:02.114 [Gateway] TX ping to 0x02...\n10:41:02.119 [Node-A ] RX <- 0x01: ping (RSSI -54)\n10:41:02.125 [Gateway] RX ACK ok"]
        end
    end
```

### 2.3 Left Panel (Port Control List)
Shows all **non-filtered** serial devices currently connected (plus optionally remembered/disconnected devices dimmed for quick recognition).

Each port row provides **direct inline controls**:
1. **Power / Connect Toggle** — Turn port listening ON/OFF with immediate visual connection state (`Connected`, `Disconnected`, `Unplugged`, `Error / Busy`).
2. **Color Swatch** — Click to assign a distinct color from a curated dark-mode high-contrast palette (or custom color).
3. **Inline Editable Name** — Rename right in the panel (e.g., `ESP32-GW`, `LoRa-Node-1`) instead of remembering `COM12`.
4. **Baud Rate Selector** — Quick inline dropdown (`9600`, `19200`, `38400`, `57600`, `115200`, `230400`, `460800`, `921600`, plus custom entry).
5. **COM Badge & Hardware Tooltip** — Displays current `COMx` number; hovering reveals hardware details (chip type, VID/PID, serial number, USB port path).
6. **Settings Button (`⚙`)** — Opens a compact per-port **Advanced Serial Settings** dialog/flyout:
   - Data Bits (`5`, `6`, `7`, `8`)
   - Parity (`None`, `Odd`, `Even`, `Mark`, `Space`)
   - Stop Bits (`1`, `1.5`, `2`)
   - Flow Control / Handshake (`None`, `RTS/CTS`, `XON/XOFF`, `Both`)
   - DTR / RTS state on connect (important for ESP32 / Arduino auto-reset avoidance!)
   - Line ending behavior (`\r\n`, `\n`, `\r`)
   - Auto-reconnect on USB re-plug (helpful during firmware flashing)

### 2.4 Interactive Device Filter Window (Separate Window)
Accessible from the main toolbar / left panel footer, this window controls which Windows COM devices are hidden vs. shown so non-serial clutter (Bluetooth SPP ports, Intel AMT SOL, virtual modems, etc.) stays out of the main workspace.

- **Live Device Table**: Displays **all** detected COM-class ports on the machine (both visible and currently filtered), including:
  - Visibility status (`Shown` / `Hidden` + which rule matched)
  - `COMx`, Friendly Name, Manufacturer, Enumerator (`USB`, `FTDIBUS`, `BTHENUM`, `ACPI`, etc.), `VID`/`PID`, Serial Number
  - One-click **Always Show** / **Always Hide** override toggles per device.
- **Interactive Filter Rules**:
  - Enable/disable built-in default exclusions (e.g., Bluetooth serial links, communications/motherboard ports, modems).
  - Add/edit/delete custom rules matching by Description substring/regex, Enumerator, Manufacturer, or VID/PID (`Exclude` or `Include` mode).
  - Real-time preview: changes immediately show which devices will appear in the main left panel.

---

## 3. Core Technical Specifications

### 3.1 Interleaved Character-by-Character Live-Line Engine
This is the signature behavior of SerialWorkBench:

1. **Line Start Ordering**:
   - Each port maintains at most **one active (open) line** at a time.
   - When the **first character** arrives on a port with no open line, a new `TerminalLine` is appended to the **bottom** of the terminal, stamped with the **arrival timestamp of that first character** and tagged with the port's color and name.
2. **Concurrent In-Place Streaming**:
   - While that line remains open (no newline/carriage return yet), subsequent characters from that port append **in-place onto that same line** character-by-character.
   - If another port begins transmitting before the first port finishes its line, the second port creates its own timestamped line **below** the first port's line. Both lines grow live in-place concurrently!
3. **Line Termination (`\n` / `\r`)**:
   - When a line terminator (`\r\n`, `\n`, or `\r`) is received on a port, that port's active line is **closed/finalized**.
   - The **next** character received from that port starts a **new timestamped line at the bottom** of the terminal.

#### Walkthrough Example
Suppose **Port A** (`Gateway`, Blue) and **Port B** (`Node`, Amber) transmit overlapping messages:

| Time | Incoming Event | Live Terminal View |
| :--- | :--- | :--- |
| `10:00:01.010` | Port A receives `"TX "` | `10:00:01.010 [Gateway] TX ` *(open)* |
| `10:00:01.015` | Port B receives `"RX "` | `10:00:01.010 [Gateway] TX ` *(open)*<br>`10:00:01.015 [Node   ] RX ` *(open)* |
| `10:00:01.020` | Port A receives `"ping\r\n"` | `10:00:01.010 [Gateway] TX ping` *(closed)*<br>`10:00:01.015 [Node   ] RX ` *(open)* |
| `10:00:01.025` | Port B receives `"ok"` | `10:00:01.010 [Gateway] TX ping` *(closed)*<br>`10:00:01.015 [Node   ] RX ok` *(open)* |
| `10:00:01.030` | Port A receives `"ACK"` | `10:00:01.010 [Gateway] TX ping` *(closed)*<br>`10:00:01.015 [Node   ] RX ok` *(open)*<br>`10:00:01.030 [Gateway] ACK` *(open — new line at bottom!)* |

#### Edge Cases Handled by the Engine
- **`\r\n` Coalescing**: A `\n` immediately following `\r` completes the same line break rather than creating an extra phantom blank line.
- **Stateful Decoding**: Per-port `System.Text.Decoder` (UTF-8 default, with fallback) prevents split multi-byte characters from garbling across buffer reads.
- **Non-Printable / Control Chars**: Safe rendering or optional escape display (e.g., `\0`, ANSI escape code stripping in Phase 3, optional ANSI color support later).
- **Runaway Line Guard**: Configurable max line length defaulting to **512 characters** (enabled by default). If an open line reaches the limit without a CR/LF, it is automatically finalized/closed so the next incoming character starts a new timestamped line at the bottom.
- **Performance & Smoothness**:
  - Dedicated background `BaseStream.ReadAsync` loop per open port (avoids legacy `SerialPort.DataReceived` latency/threading issues).
  - UI updates coalesced at ~30–60 Hz via batch flush, paired with a virtualized terminal view and bounded ring-buffer scrollback (e.g., 50,000 lines default) so high-speed multi-port bursts stay silky smooth.
  - **Smart Auto-Scroll**: Automatically sticks to the bottom when the user is at the end; pauses auto-scroll when the user scrolls up to inspect earlier lines.

---

### 3.2 Hardware Device Identity & COM Port Tracking
Because Windows reassigns `COMx` numbers across reboots or USB hubs, SerialWorkBench will query low-level Windows PnP device metadata (via **SetupAPI / CfgMgr32** `DEVPKEY_Device_*` properties, avoiding slow WMI polling) and match devices using a **3-Tier Identity Strategy**:

```mermaid
flowchart TD
    D["Detected Serial Device"] --> T1{"Has valid unique\nUSB Serial Number?"}
    T1 -- "Yes (FTDI, CP2102N,\nESP32-S3/C3, RP2040, Arduino)" --> ID1["Tier 1 Identity\nVID + PID + SerialNumber\n(Follows device on ANY USB port)"]
    T1 -- "No (CH340/CH341,\ngeneric PL2303)" --> T2{"Has stable USB\nLocation Path?"}
    T2 -- "Yes" --> ID2["Tier 2 Identity\nVID + PID + USB LocationPath\n(Follows device on same USB hub/port)"]
    T2 -- "Moved to new port /\nNo Location Path" --> ID3["Tier 3 Fallback\nDevice Type (VID + PID / CH340)\n+ Prompt or auto-match profile"]
```

- **Tier 1 (Unique Hardware Serial)**: Inspects the device (and its parent USB device node for composite CDC devices) for a real hardware serial number (filtering out Windows-generated `&` port-hash instance IDs and known dummy serials like `0001` or `12345678`). Saved name, color, and serial settings follow the board to **any USB port**.
- **Tier 2 (Physical USB Hub/Port Path)**: For chips without unique serial numbers (like **CH340**), `DEVPKEY_Device_LocationPaths` identifies the exact physical USB hub + port chain. Re-plugging into the same hub port restores its exact profile even if the `COMx` number changes.
- **Tier 3 (Device Type Fallback)**: Uses `VID + PID` and friendly chip label (e.g., `CH340`, `CP210x`, `FT232R`) so the user can clearly recognize the adapter type and reassign a saved profile if moved to a different USB port.
- **Instant Hot-Plug Detection**: Uses Windows `WM_DEVICECHANGE` (`DBT_DEVICEARRIVAL` / `DBT_DEVICEREMOVECOMPLETE`) for immediate plug/unplug events without polling.

---

## 4. Proposed Architecture & Tech Stack

| Layer | Technology | Rationale |
| :--- | :--- | :--- |
| **Runtime** | **.NET 10** (`net10.0-windows`) | Already installed (`10.0.300`); best performance and latest C# features. |
| **UI Framework** | **WPF + WPF-UI** *(Confirmed)* | Native Windows performance, modern Windows 11 dark Fluent controls, rock-solid single-file/XCOPY deployment, easy high-speed custom/virtualized rendering. |
| **Architecture** | **MVVM** (`CommunityToolkit.Mvvm`) | Clean separation between UI views and testable core logic. |
| **Serial I/O** | `System.IO.Ports` (`BaseStream.ReadAsync`) | Reliable async streaming without `DataReceived` thread-pool stalls. |
| **PnP / Hardware IDs** | Win32 `setupapi.dll` + `cfgmgr32.dll` P/Invoke | Fast, dependency-free access to USB serial numbers, parent nodes, and `LocationPaths`. |
| **Persistence** | `System.Text.Json` in `%AppData%\SerialWorkBench\` | Human-readable `devices.json`, `filters.json`, and `settings.json`. |
| **Testing** | **xUnit** | Unit tests for the interleaved line engine, CR/LF state machine, filter rules, and identity resolver (including simulated multi-port streams). |

### Planned Solution Structure
- `SerialWorkBench.Core` — Platform-independent models, interleaved line engine, filter rule evaluator, device identity matcher, settings persistence.
- `SerialWorkBench.Hardware` — Windows PnP/SetupAPI discovery, `WM_DEVICECHANGE` monitor, `SerialPort` async session manager.
- `SerialWorkBench.App` — Dark Fluent WPF desktop UI (Main Window, Port Sidebar, Terminal View, Port Settings Flyout, Filter Settings Window).
- `SerialWorkBench.Tests` — Automated unit & stress tests for core logic.

---

## 5. Phased Implementation Roadmap

Each phase produces a runnable, testable checkpoint for us to verify together before moving forward.

### Phase 0 — Hardware ID Investigation & Solution Scaffolding
- Initialize Git repo, `.NET 10` solution structure (`Core`, `Hardware`, `App`, `Tests`).
- Run a lightweight PnP device probe against real microcontrollers (CH340, FTDI, ESP32, etc.) to inspect what Windows exposes for Hardware IDs, Serial Numbers, and USB Location Paths.
- Validate the 3-tier identity strategy against real hardware data.

### Phase 1 — Modern Dark UI Shell & Live Port Panel
- Dark Fluent main window with resizable left sidebar and placeholder terminal pane.
- Live COM port discovery + instant USB plug/unplug detection.
- Interactive left sidebar rows: On/Off toggle (UI state), color swatch picker, inline rename, baud rate dropdown, and `⚙` button opening the per-port Advanced Serial Settings dialog.
- JSON persistence of per-port settings.

### Phase 2 — Interactive Device Filter Window
- Build the separate **Filter Settings** window showing all detected COM-class devices and their PnP metadata.
- Implement sensible default filters (hiding Bluetooth SPP, AMT/SOL, modems, etc.).
- Support interactive per-device include/exclude overrides and custom filter rules with live preview and instant filtering of the left sidebar.

### Phase 3 — Multi-Port Serial Engine & Interleaved Live-Line Terminal
- Implement async multi-port `SerialPort` session manager with safe connect/disconnect, DTR/RTS options, and hot-unplug error handling.
- Implement and unit-test the **Interleaved Live-Line Engine** (start-order timestamped lines, in-place character-by-character appending on concurrent open lines, `\r\n`/`\n`/`\r` line completion, 512-char Runaway Line Guard).
- Build the high-performance color-coded dark terminal view with smart auto-scroll, Clear button, and timestamp display.
- **Verification Milestone**: Test live with 2+ real microcontrollers talking to each other (plus a built-in simulated traffic test harness).

### Phase 4 — Persistent Hardware Identity & Auto-Reconnect
- Integrate the 3-tier hardware identity resolver (`Unique Serial` → `USB Location Path` → `Device Type/CH340`).
- Automatically restore Name, Color, Baud Rate, and Advanced Settings when a device changes COM ports.
- Show remembered/unplugged devices gracefully and support optional **Auto-Reconnect** (ideal when flashing firmware so the port releases/reacquires smoothly).

### Phase 5 — Developer Polish & Quality-of-Life Features
- Terminal search / text filter & per-port quick visual mute/solo (hide from view without closing the port).
- Export / log capture (`.log` / `.csv`) and copy selected lines.
- Timestamp display modes (`HH:mm:ss.fff` wall-clock vs. `+Δms` relative delta from previous line).
- **Receive-Only Scope**: Focused purely on high-reliability multi-port reception; optional future ideas (e.g., Hex view, ANSI color support, TX bar) are deferred beyond Phase 5.

---

## 6. Confirmed Decisions

1. **UI Framework**: **WPF + WPF-UI** on `.NET 10` (`net10.0-windows`).
2. **Transmit (TX)**: **Receive-only** for now.
3. **Terminal Line Coloring**: **Full-line coloring** per port using a curated palette of high-contrast colors tuned for readability on a dark background (plus custom color picker).
4. **Runaway Line Guard**: Enabled by default at **512 characters** (configurable).
5. **Repository**: Public GitHub repository (`SerialWorkBench`) with phased development and Conductor tracking.
