# Changelog

## BETA 0.5.0

- 扫描结果集中显示总估值、市场价、商人价和每格价值。点击物品可查看 24 小时或 7 天行情。
- 单物品识别和整屏扫描均可从面板启动。点击后窗口暂时收起，约 2 秒后识别。原有快捷键继续可用。
- 顶栏可直接切换 PvP、PvE 和赛季服。查价和收藏共用输入框，各页切换不再改变窗口大小。
- 新增「萤石」深色主题。老用户可在「设置」中切换。物品图标按物品 ID 从 tarkov.dev 加载，图标缺失时仍可查价。

## BETA 0.3.5 - 2026-09-15

- Added flea-market fee and estimated net proceeds using item base prices and hideout reduction levels.
- Added 24h price volatility to favorites and single-item scan results.
- Reworked settings into a compact two-column layout without the page scrollbar.
- Reduced duplicate fallback OCR work for full-inventory scans and verified the existing benchmark results remain unchanged.

## BETA 0.3.0 - 2026-09-13

- Added mode-specific local price history sampled from successful full market refreshes, reusing the existing refresh interval (60 minutes by default) and 30-day retention/compaction.
- Added cached 1h, 24h and 7d statistics, using the 24h median as the default scan baseline and ignoring invalid or insufficient samples.
- Added configurable scan volatility hints (on by default, 10% threshold) and an offline price-market window with gainers, losers and 24h/7d trend views.
- Kept OCR paths on an in-memory statistics lookup; history files are not traversed during single-item or inventory scans.

## BETA 0.2.2 - 2026-08-30

- Added optional full-scan swap suggestions that compare eligible high-value loot-container items against lower-value backpack items.
- Added numbered green “swap in” and red “swap out” outlines, estimated gain, a feature toggle and a configurable minimum gain.
- Included barter items, keys, keycards, portable containers and reliably read RUB stacks while excluding medicine, injectors, ammunition, magazines, grenades, provisions, weapons, modifications, armor, rigs and backpacks.
- Protected known task and hideout requirement items from drop recommendations.
- Added a seven-day, mode-specific static metadata cache for PvP, PvE and seasonal data, with offline fallback and no dependency on the game process.
- Kept recommendations advisory only: LootPilot does not click, move items or synthesize input.

## BETA 0.2.1 - 2026-08-29

- Added a resolution-scaled carried-area fallback so changing tactical-rig and backpack heights no longer leaves entire equipment sections unscanned.
- Kept precise grid detection authoritative for the stash, containers, rig, pockets, backpack and secure container.
- Positioned fallback results from their OCR text anchors instead of a fixed synthetic row layout.
- Suppressed fallback results inside precise grids and ignored carried-area section headers to prevent duplicate or displaced price labels.
- Regressed the change against variable-height carried layouts and a 3x8 backpack screenshot while preserving right-side stash/container detection.

## BETA 0.2.0 - 2026-08-24

- Split recognition performance into independent single-item and full-screen settings, defaulting to Fast for single-item scans and Precise for full-screen scans.
- Redesigned the main window with a consistent two-column card system, compact settings layout and integrated frameless window controls.
- Added local item favorites with three compact preview cards, best-price display and an overflow popup for the complete list.
- Added tooltip-first single-item recognition across Fast, Balanced and Precise modes, with mode-specific fallback strategies.
- Scaled single-item tooltip capture geometry, cursor offsets and OCR enlargement for 1440p/4K game content.
- Improved OCR preprocessing, catalog lookup, screen geometry handling and full-inventory scan performance.
- Added display scaling detection, UI scale controls, local grid calibration and fixed overlay positioning.
- Removed obsolete map assets from published packages and preserved the external screenshot/local parsing isolation boundary.
- Visually verified the scan page, favorites popup, settings page, window chrome, maximize and restore behavior.
- Corrected 1440p/4K and mixed-DPI overlay placement by separating Win32 physical pixels from WPF device-independent coordinates.
- Unified full-screen labels, single-item overlays, scan feedback and saved positions on a Per-Monitor V2 positioning path.

## 0.12.11 - 2026-08-24

- Replaced the native Windows title bar with integrated window controls in the app header.
- Preserved dragging, double-click maximize/restore, edge resizing, minimize and close behavior.

## 0.12.10 - 2026-08-24

- Stretched the save-and-apply button to fill the remaining settings row height and align with the shortcut card bottom edge.

## 0.12.9 - 2026-08-24

- Changed favorites to three compact horizontal cards with an overflow popup.
- Fixed overflow overlap, popup text contrast, and left alignment of the save button.
- Visually verified the scan page, favorites popup, and recognition settings in the packaged app.

## 0.12.8 - 2026-08-23

- Added a left-aligned Favorites entry at the bottom of the primary sidebar.
- Added local-only item favorites with search, current-mode pricing, usage labels and removal.
- Persisted favorite item IDs in `%LOCALAPPDATA%/LootPilot/favorites.json` and refreshed displayed prices with the active catalog.

## 0.12.7 - 2026-08-23

- Unified the display-detection and game-UI-scale dropdowns with the active LootPilot theme, including dark-theme text contrast.
- Tuned ONNX Runtime for hybrid-core CPUs with bounded intra-op threads and memory-pattern reuse while keeping the CPU memory arena disabled.
- Reduced unmatched-cell OCR fallback from a forced 4x scale to an adaptive 3x minimum and reserved full-grid enhancement for materially unresolved grids.
- Reduced the 14-image Balanced benchmark average from 18.61 seconds to 7.14 seconds without changing the detected-item count.

## 0.12.6 - 2026-08-23

- Cached normalized item-name search data instead of rebuilding it for every OCR token.
- Replaced per-candidate two-dimensional edit-distance matrices with reusable row buffers.
- Added full-inventory timing diagnostics for capture, grid detection, occupancy, OCR, matching and post-processing.
- Added an offline reference-image benchmark tool for repeatable performance comparisons; it is not included in the release package.

## 0.12.5 - 2026-08-23

- Removed the experimental map navigation, screenshot-coordinate tracker and all map assets.
- Returned LootPilot to a focused price-recognition application.
- Removed map settings and map resources from the self-contained Windows package.

## 0.12.4 - 2026-08-21

- Standardized the brand lockup as product name, Chinese descriptor and English descriptor.
- Increased header breathing room while retaining high-quality icon and ClearType rendering.

## 0.12.3 - 2026-08-21

- Restored ClearType and ideal text formatting after the navigation redesign.
- Use Microsoft YaHei UI for Chinese UI text and Segoe UI for the Latin brand lockup.
- Restored Fant high-quality logo scaling and disabled pixel snapping on the logo.

## 0.12.2 - 2026-08-21

- Merged pricing, OCR, hotkey, theme and display settings into the Price Recognition section.
- Reduced primary navigation to Price Recognition and Map Navigation.
- Added responsive scroll containers and direct save actions for both price and map configuration.
- Refined typography, rounded buttons, selected tabs, spacing and hover/pressed states.

## 0.12.1 - 2026-08-21

- Rebuilt the main window around a persistent primary sidebar.
- Separated price recognition, map navigation and application settings into independent sections.
- Added secondary tabs for scan help, live map tracking and map configuration.
- Preserved all existing hotkey, OCR, pricing, theme and screenshot-tracker controls in the new structure.

## 0.12.0 - 2026-08-21

- Added a local watcher for Escape from Tarkov's native screenshot folder.
- Added fail-closed parsing of screenshot filename position, quaternion and auxiliary values.
- Added duplicate-event suppression and startup protection against replaying old screenshots.
- Added an experimental always-on-top location/heading/trajectory verification window.
- Added per-map world bounds and heading rotation for ten maps, with fail-closed out-of-bounds handling.
- Added optional local map-image loading without bundling third-party map artwork.
- Added optional startup monitoring, a configurable screenshot path and manual read-latest fallback.
- The tracker does not open, upload or delete screenshots and does not synthesize input.

## 0.11.3 - 2026-08-21

- Added resolution-aware tooltip capture for 720p through 4K, 16:9, 16:10 and ultrawide displays.
- Added foreground client-area detection for windowed and borderless game modes.
- Added automatic upper/lower and left/right tooltip placement near screen edges.
- Scaled OCR preprocessing inversely with source resolution to avoid unnecessary 1440p/4K latency.
- Preserved explicit stretched-display and configurable game UI scale support.

## 0.11.2 - 2026-08-14

- Added tooltip-first Chinese item-name recognition and background OCR warm-up.
- Reduced displaced matches by restricting OCR to the native hover tooltip near the pointer.

## 0.11.1

- Fixed release builds failing to scan when `tesseract.exe` is not installed.
- Tesseract is now an optional compatibility channel; bundled neural OCR remains available by default.
- Added publish-time validation for bundled OCR model assets.

## 0.11.0 - 2026-08-09

- 首次公开源码与测试版发布。
- 提供单物品扫描与全背包扫描流程。
- 使用本地 OCR、物品匹配和第三方价格数据源。
- 明确 1080p 主要适配范围、隐私边界与当前识别限制。
