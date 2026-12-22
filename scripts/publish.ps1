param([string]$Runtime = "win-x64")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$version = "BETA-0.4.0"
$out = Join-Path $root "artifacts\LootPilot-$version-$Runtime"
$archive = Join-Path $root "artifacts\LootPilot-$version-$Runtime.zip"
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
dotnet publish "$root\src\TarkovPriceOverlay\TarkovPriceOverlay.csproj" `
  -c Release -r $Runtime --self-contained true -o $out
Copy-Item "$root\README.md" "$out\README.md" -Force
Copy-Item "$root\LICENSE" "$out\LICENSE" -Force
Copy-Item "$root\THIRD-PARTY-NOTICES.md" "$out\THIRD-PARTY-NOTICES.md" -Force
if (-not (Test-Path "$out\ocr-models\PP-OCRv6_det_small.onnx")) {
  throw "Publish validation failed: bundled OCR models are missing."
}
if (Test-Path "$out\maps") {
  throw "Publish validation failed: removed map assets are still present."
}
Compress-Archive -Path "$out\*" -DestinationPath $archive -CompressionLevel Optimal
Write-Host "Published: $out"
Write-Host "Archive: $archive"
