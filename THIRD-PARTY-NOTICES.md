# Third-party notices

LootPilot includes or depends on the following third-party software and model assets. Their licenses apply to those components independently of LootPilot's MIT license.

## Item thumbnails

LootPilot requests item thumbnails from https://assets.tarkov.dev/ by item ID. These images are not included in this distribution.

## RapidOcrNet 3.0.0

- Project/package: <https://www.nuget.org/packages/RapidOcrNet/3.0.0>
- License: Apache License 2.0
- Use: .NET OCR inference and its transitive runtime dependencies

## PaddleOCR / PP-OCR models

- Project: <https://github.com/PaddlePaddle/PaddleOCR>
- License: Apache License 2.0
- Included assets: PP-OCRv6 detection and recognition ONNX models, direction classifier model, and recognition dictionary under `src/TarkovPriceOverlay/Assets/OcrModels/`
- Model files may have been converted to ONNX for local inference; the original project attribution and license remain applicable.

The Apache License 2.0 text is available at <https://www.apache.org/licenses/LICENSE-2.0>.

## Task reference

PvP and PvE objectives, dependencies, trader and item names are derived from https://json.tarkov.dev/ (regular and pve). Refresh with scripts/tasks.mjs. Escape from Tarkov belongs to Battlestate Games.

## External data services

LootPilot can request public item-price data from `api.eftarkov.com` and `api.tarkov.dev`. These services are not bundled with, operated by, or guaranteed by LootPilot. Their availability, data and terms remain controlled by their respective operators.

## Community map-coordinate metadata

- Source: <https://github.com/TarkovTracker/tarkovdata/blob/master/maps.json>
- Use: world-coordinate bounds and coordinate rotation used by the experimental local map tracker
- LootPilot does not bundle the repository's SVG map artwork. Users may supply a map image they are independently permitted to use.
