# Track Spec: Phase 2 — Interactive Device Filter Window

## Goal
Keep non-serial and unwanted COM devices (Bluetooth SPP links, Intel AMT/SOL, modems, legacy ACPI ports, or specific lab instruments like a power profiler) out of the main sidebar using a transparent, interactive separate Filter Settings window with live preview and JSON persistence.

## Deliverables
1. **Core Filter Engine & Persistence** (`SerialWorkBench.Core`):
   - `DeviceFilterModels` (`FilterAction`, `FilterField`, `DeviceFilterRule`, `DeviceOverrideMode`, `DeviceFilterConfiguration`, `DeviceFilterDecision`).
   - Built-in toggleable default rules (Bluetooth SPP, Intel AMT/SOL, Modems, ACPI motherboard COM, virtual ROOT/com0com).
   - `DeviceFilterEvaluator` with deterministic precedence: Per-device Override (`AlwaysShow`/`AlwaysHide`) → Enabled `Include` rule → Enabled `Exclude` rule → Default Show.
   - `JsonFilterConfigStore` saving atomically to `%AppData%\SerialWorkBench\filters.json`.
2. **Main Window Integration** (`SerialWorkBench.App`):
   - Filter visible ports dynamically in `MainViewModel` while keeping live hot-plug updates synchronized.
   - Display hidden port count badge on the `Filter Settings…` button.
3. **Interactive Filter Settings Window** (`SerialWorkBench.App`):
   - Separate dark Fluent window showing all detected COM devices (Shown & Hidden), their PnP metadata, exact match reason, and one-click `Auto` / `Always Show` / `Always Hide` override selector.
   - Interactive Filter Rules list (toggle built-in/custom rules, add new rule, delete custom rules, create a hide rule from a device, reset defaults) with instant live sync to the main sidebar.
4. **Tests** (`SerialWorkBench.Tests`):
   - Comprehensive unit tests for `DeviceFilterEvaluator` and `JsonFilterConfigStore`.
