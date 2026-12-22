using System.Drawing;
using System.Diagnostics;
using TarkovPriceOverlay.Configuration;
using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

public sealed class InventoryScanCoordinator
{
    private readonly ScreenCaptureService _capture;
    private readonly IInventoryGridDetector _grids;
    private readonly IInventoryOccupancyDetector _occupancy;
    private readonly IOcrLayoutService _ocr;
    private readonly ItemCatalogService _catalog;
    private readonly AppSettings _settings;
    private long _ocrTimestampTicks;
    private long _matchingTimestampTicks;
    public InventoryScanTimings LastTimings { get; private set; } = InventoryScanTimings.Empty;

    public InventoryScanCoordinator(
        ScreenCaptureService capture,
        IInventoryGridDetector grids,
        IInventoryOccupancyDetector occupancy,
        IOcrLayoutService ocr,
        ItemCatalogService catalog,
        AppSettings settings)
        => (_capture, _grids, _occupancy, _ocr, _catalog, _settings) =
            (capture, grids, occupancy, ocr, catalog, settings);

    public async Task<IReadOnlyList<DetectedInventoryItem>> ScanAsync(
        Action? onCaptured = null, CancellationToken ct = default)
    {
        var captureWatch = Stopwatch.StartNew();
        using var frame = _capture.CaptureCurrentScreen();
        captureWatch.Stop();
        onCaptured?.Invoke();
        return await ScanFrameCoreAsync(frame, captureWatch.Elapsed, ct);
    }

    public async Task<IReadOnlyList<DetectedInventoryItem>> ScanFrameAsync(
        CapturedRegion frame, CancellationToken ct = default)
        => await ScanFrameCoreAsync(frame, TimeSpan.Zero, ct);

    private async Task<IReadOnlyList<DetectedInventoryItem>> ScanFrameCoreAsync(
        CapturedRegion frame, TimeSpan captureElapsed, CancellationToken ct)
    {
        Interlocked.Exchange(ref _ocrTimestampTicks, 0);
        Interlocked.Exchange(ref _matchingTimestampTicks, 0);
        var stageWatch = Stopwatch.StartNew();
        var grids = _grids.Detect(frame.Image);
        var gridElapsed = stageWatch.Elapsed;
        stageWatch.Restart();
        var occupiedByGrid = _occupancy.DetectMany(frame.Image, grids)
            .ToDictionary(pair => pair.Key,
                pair => (IReadOnlySet<(int Column, int Row)>)(pair.Key.Kind == "随身区域"
                    ? (from row in Enumerable.Range(0, pair.Key.VisibleRows)
                       from column in Enumerable.Range(0, pair.Key.VisibleColumns)
                       select (column, row)).ToHashSet()
                    : pair.Value.Select(cell =>
                        (cell.CellBounds.X, cell.CellBounds.Y)).ToHashSet()));
        var occupancyElapsed = stageWatch.Elapsed;
        stageWatch.Restart();
        var mode = _settings.InventoryRecognitionMode;
        IReadOnlyList<DetectedInventoryItem> matches;
        if (mode.Equals("Fast", StringComparison.OrdinalIgnoreCase))
        {
            var collected = new List<DetectedInventoryItem>();
            foreach (var grid in grids)
                collected.AddRange(await ScanGridAsync(frame, grid,
                    useAllLanguageOrders: false, scale: 1,
                    neuralOnly: true, enableCellFallback: false, ct,
                    occupiedByGrid[grid]));
            matches = collected;
        }
        else if (mode.Equals("Parallel", StringComparison.OrdinalIgnoreCase))
        {
            var collected = new List<DetectedInventoryItem>();
            foreach (var grid in grids)
                collected.AddRange(await ScanQualityGridAsync(
                    frame, grid, precise: true, occupiedByGrid[grid], ct));
            matches = collected;
        }
        else
        {
            var collected = new List<DetectedInventoryItem>();
            foreach (var grid in grids)
                collected.AddRange(await ScanQualityGridAsync(
                    frame, grid, precise: false, occupiedByGrid[grid], ct));
            matches = collected;
        }

        var recognitionElapsed = stageWatch.Elapsed;
        stageWatch.Restart();
        var preciseGridBounds = grids
            .Where(grid => grid.Kind != "随身区域")
            .Select(grid => new Rectangle(
                frame.Origin.X + grid.Bounds.X,
                frame.Origin.Y + grid.Bounds.Y,
                grid.Bounds.Width,
                grid.Bounds.Height))
            .ToArray();
        var strongestPerAnchor = matches
            // The carried-area pass is a safety net for variable layouts. If
            // its estimated item centre already lands inside a precise grid,
            // let that lattice-backed result own the slot instead of drawing a
            // second, potentially one-cell-shifted label.
            .Where(item => item.GridKind != "随身区域" ||
                           !preciseGridBounds.Any(bounds =>
                               bounds.Contains(
                                   item.ScreenBounds.Left + item.ScreenBounds.Width / 2,
                                   item.ScreenBounds.Top + item.ScreenBounds.Height / 2)))
            .GroupBy(x => (x.GridKind, X: x.ScreenBounds.X, Y: x.ScreenBounds.Y))
            .Select(group => group.OrderByDescending(x => x.Confidence).First())
            .ToList();
        var result = RemoveOverlappingDuplicates(strongestPerAnchor);
        LastTimings = new InventoryScanTimings(captureElapsed, gridElapsed,
            occupancyElapsed, recognitionElapsed, stageWatch.Elapsed,
            TimestampTicksToTimeSpan(Interlocked.Read(ref _ocrTimestampTicks)),
            TimestampTicksToTimeSpan(Interlocked.Read(ref _matchingTimestampTicks)));
        return result;
    }

    private async Task<IReadOnlyList<DetectedInventoryItem>> ScanQualityGridAsync(
        CapturedRegion frame, InventoryGridRegion grid, bool precise,
        IReadOnlySet<(int Column, int Row)> occupied, CancellationToken ct)
    {
        if (occupied.Count == 0) return [];
        var baseline = await ScanGridAsync(frame, grid,
            useAllLanguageOrders: false, scale: 1,
            neuralOnly: true, enableCellFallback: false, ct, occupied);
        var fallback = await ScanUnmatchedCellsBatchAsync(
            frame, grid, occupied, baseline, useHybridOcr: false, ct);
        var combined = baseline.Concat(fallback).ToList();
        var unresolved = occupied.Count(cell =>
            !IsCellCovered(frame, grid, cell.Column, cell.Row, combined));
        // The missing-cell montage has already retried every unresolved slot at
        // 4x scale. Re-running the complete grid for only one or two stubborn
        // cells repeats the most expensive OCR work with little extra coverage.
        var enhancedPassThreshold = Math.Max(4,
            (int)Math.Ceiling(occupied.Count * 0.25));
        if (unresolved >= enhancedPassThreshold &&
            grid.Kind is "弹挂" or "口袋" or "背包" or "安全箱" or "容器")
        {
            var enhanced = await ScanGridAsync(frame, grid,
                useAllLanguageOrders: false, scale: _settings.OcrImageScale,
                neuralOnly: true, enableCellFallback: false, ct, occupied);
            combined.AddRange(enhanced);
        }
        if (precise)
        {
            var confirmed = await ScanUnmatchedCellsBatchAsync(
                frame, grid, occupied, combined, useHybridOcr: true, ct);
            combined.AddRange(confirmed);
        }
        return combined;
    }

    private async Task<IReadOnlyList<DetectedInventoryItem>> ScanGridAsync(
        CapturedRegion frame, InventoryGridRegion grid, bool useAllLanguageOrders,
        int scale, bool neuralOnly, bool enableCellFallback, CancellationToken ct,
        IReadOnlySet<(int Column, int Row)>? occupiedCells = null)
    {
        var broadCarriedArea = grid.Kind == "随身区域";
        var occupied = occupiedCells ?? DetectOccupiedCells(frame.Image, grid);
        if (occupied.Count == 0) return [];

        using var crop = frame.Image.Clone(grid.Bounds, frame.Image.PixelFormat);
        using var enhanced = OcrImagePreprocessor.CreatePrimaryVariant(crop, scale);
        var scaleX = enhanced.Width / (double)crop.Width;
        var scaleY = enhanced.Height / (double)crop.Height;
        var ocrStarted = Stopwatch.GetTimestamp();
        IReadOnlyList<OcrTextBlock> words;
        try
        {
            words = neuralOnly && _ocr is HybridOcrService hybrid
                ? await hybrid.RecognizeNeuralBlocksAsync(enhanced, ct)
                : _ocr is IConfigurableOcrLayoutService configurable
                    ? await configurable.RecognizeBlocksAsync(enhanced, useAllLanguageOrders, ct)
                    : await _ocr.RecognizeBlocksAsync(enhanced, ct);
        }
        finally
        {
            Interlocked.Add(ref _ocrTimestampTicks, Stopwatch.GetTimestamp() - ocrStarted);
        }

        var matchingStarted = Stopwatch.GetTimestamp();
        var candidates = ExpandTextBlocks(words)
        .Where(word => word.Bounds.Width <= grid.CellWidth * scaleX * 1.35 ||
                       !word.Text.Contains(' '))
        .Select(word =>
        {
            var localX = Math.Max(0, word.Bounds.Right - Math.Max(2d, scaleX * 4d)) / scaleX;
            var localY = (word.Bounds.Top + word.Bounds.Height / 2d) / scaleY;
            var column = Math.Clamp((int)(localX / grid.CellWidth), 0, grid.VisibleColumns - 1);
            var row = Math.Clamp((int)(localY / grid.CellHeight), 0, grid.VisibleRows - 1);
            return (Word: word, Column: column, Row: row, LocalY: localY);
        })
        .Where(x => HasNearbyOccupiedCell(occupied, x.Column, x.Row))
        .Where(x => broadCarriedArea ||
            x.LocalY - x.Row * grid.CellHeight < grid.CellHeight * 0.42)
        .GroupBy(x => (x.Column, x.Row));

        var matches = new List<DetectedInventoryItem>();
        foreach (var cell in candidates)
        {
            var cellWords = cell.ToList();
            var text = string.Join(" ", cellWords.OrderBy(x => x.Word.Bounds.Left)
                .Select(x => x.Word.Text));
            if (text.Count(char.IsLetterOrDigit) < 2) continue;
            if (broadCarriedArea && IsCarriedAreaUiLabel(text)) continue;
            var normalizedText = new string(text.ToUpperInvariant()
                .Where(char.IsLetterOrDigit).ToArray());
            var containsCjk = text.Any(character => character is >= '\u3400' and <= '\u9FFF');
            if (!containsCjk && normalizedText.Length <= 2 &&
                normalizedText is not ("TT" or "PP" or "F1")) continue;
            var (item, score) = _catalog.FindBest(text);
            // A detector block can bridge neighboring slots. Prefer an atomic
            // token when it independently gives a stronger catalog match.
            var atomic = cellWords
                .Where(candidate => !candidate.Word.Text.Contains(' '))
                .Select(candidate =>
                {
                    var match = _catalog.FindBest(candidate.Word.Text);
                    return (candidate.Word.Text, match.Item, match.Score);
                })
                .Where(match => match.Item is not null)
                .OrderByDescending(match => match.Score)
                .FirstOrDefault();
            if (atomic.Item is not null && atomic.Score >= score)
                (text, item, score) = (atomic.Text, atomic.Item, atomic.Score);
            var ocrConfidence = cellWords.Average(x => x.Word.Confidence);
            var combined = score * 0.8 + ocrConfidence * 0.2;
            var minimumCatalogScore = containsCjk ? 0.76 : 0.84;
            if (item is null || score < minimumCatalogScore || combined < 0.78) continue;

            var anchor = cellWords.Select(candidate =>
                {
                    var (anchorItem, anchorScore) = _catalog.FindBest(candidate.Word.Text);
                    return (Candidate: candidate, Item: anchorItem, Score: anchorScore);
                })
                .Where(candidate => candidate.Item?.Id.Equals(
                    item.Id, StringComparison.OrdinalIgnoreCase) == true)
                .OrderByDescending(candidate => candidate.Score)
                .ThenByDescending(candidate => candidate.Candidate.Word.Confidence)
                .Select(candidate => candidate.Candidate)
                .FirstOrDefault();
            var anchorColumn = anchor.Word is null
                ? cell.Key.Column
                : EstimateAnchorColumn(anchor.Word, item, scaleX, grid);
            var anchorRow = anchor.Word is null ? cell.Key.Row : anchor.Row;
            var bounds = broadCarriedArea
                ? CreateBroadItemBounds(frame, grid,
                    anchor.Word?.Bounds ?? Rectangle.Union(
                        cellWords[0].Word.Bounds, cellWords[^1].Word.Bounds),
                    scaleX, scaleY, item.Width, item.Height)
                : CreateItemBounds(frame, grid, anchorColumn, anchorRow,
                    item.Width, item.Height);
            var (stackCount, stackCountReliable) =
                LootSwapSuggestionService.IsCurrency(item)
                    ? ReadCurrencyStack(words, frame, grid, bounds, scaleX, scaleY)
                    : (1, false);
            matches.Add(new(item, bounds, combined, grid.Kind, text,
                stackCount, stackCountReliable));
        }
        if (enableCellFallback &&
            grid.Kind is "弹挂" or "口袋" or "背包" or "安全箱")
            matches.AddRange(await ScanUnmatchedCellsBatchAsync(
                frame, grid, occupied, matches, useHybridOcr: false, ct));
        Interlocked.Add(ref _matchingTimestampTicks, Stopwatch.GetTimestamp() - matchingStarted);
        return matches;
    }

    private static (int Count, bool Reliable) ReadCurrencyStack(
        IReadOnlyList<OcrTextBlock> words,
        CapturedRegion frame,
        InventoryGridRegion grid,
        Rectangle screenBounds,
        double scaleX,
        double scaleY)
    {
        var localLeft = (screenBounds.Left - frame.Origin.X - grid.Bounds.Left) * scaleX;
        var localTop = (screenBounds.Top - frame.Origin.Y - grid.Bounds.Top) * scaleY;
        var localRight = (screenBounds.Right - frame.Origin.X - grid.Bounds.Left) * scaleX;
        var localBottom = (screenBounds.Bottom - frame.Origin.Y - grid.Bounds.Top) * scaleY;
        var lowerBand = localTop + (localBottom - localTop) * 0.48;

        foreach (var word in words.OrderByDescending(word => word.Confidence))
        {
            var centerX = word.Bounds.Left + word.Bounds.Width / 2d;
            var centerY = word.Bounds.Top + word.Bounds.Height / 2d;
            if (centerX < localLeft || centerX > localRight ||
                centerY < lowerBand || centerY > localBottom) continue;
            if (word.Text.Contains('/') || word.Text.Any(char.IsLetter)) continue;
            var digits = string.Concat(word.Text.Where(char.IsDigit));
            if (digits.Length == 0 || !int.TryParse(digits, out var count) || count <= 1)
                continue;
            return (count, true);
        }
        return (1, false);
    }

    private static bool IsCarriedAreaUiLabel(string text)
    {
        var compact = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
        return compact.Contains("特殊装备栏", StringComparison.OrdinalIgnoreCase) ||
               compact.Equals("口袋", StringComparison.OrdinalIgnoreCase) ||
               compact.Equals("背包", StringComparison.OrdinalIgnoreCase) ||
               compact.Equals("安全箱", StringComparison.OrdinalIgnoreCase) ||
               compact.Contains("战术胸挂", StringComparison.OrdinalIgnoreCase) ||
               compact.Equals("弹挂", StringComparison.OrdinalIgnoreCase);
    }

    private static Rectangle CreateBroadItemBounds(
        CapturedRegion frame,
        InventoryGridRegion grid,
        Rectangle textBounds,
        double scaleX,
        double scaleY,
        int itemWidth,
        int itemHeight)
    {
        // Tarkov draws the short name along the top edge of the item's
        // rightmost cell. Unlike a synthetic 8x13 lattice, this remains true
        // when taller equipment shifts pockets, backpacks and secure containers.
        var localRight = textBounds.Right / Math.Max(0.01, scaleX) + 4;
        var localTop = textBounds.Top / Math.Max(0.01, scaleY) - 3;
        var width = Math.Max(1, (int)Math.Round(itemWidth * grid.CellWidth));
        var height = Math.Max(1, (int)Math.Round(itemHeight * grid.CellHeight));
        var left = grid.Bounds.Left + (int)Math.Round(localRight) - width;
        var top = grid.Bounds.Top + (int)Math.Round(localTop);
        left = Math.Clamp(left, grid.Bounds.Left, Math.Max(grid.Bounds.Left, grid.Bounds.Right - width));
        top = Math.Clamp(top, grid.Bounds.Top, Math.Max(grid.Bounds.Top, grid.Bounds.Bottom - height));
        return Rectangle.FromLTRB(
            frame.Origin.X + left,
            frame.Origin.Y + top,
            frame.Origin.X + Math.Min(grid.Bounds.Right, left + width),
            frame.Origin.Y + Math.Min(grid.Bounds.Bottom, top + height));
    }

    private HashSet<(int Column, int Row)> DetectOccupiedCells(
        Bitmap image, InventoryGridRegion grid)
        => grid.Kind == "随身区域"
            ? (from row in Enumerable.Range(0, grid.VisibleRows)
               from column in Enumerable.Range(0, grid.VisibleColumns)
               select (column, row)).ToHashSet()
            : _occupancy.Detect(image, grid)
                .Select(cell => (cell.CellBounds.X, cell.CellBounds.Y)).ToHashSet();

    private async Task<IReadOnlyList<DetectedInventoryItem>> ScanUnmatchedCellsBatchAsync(
        CapturedRegion frame,
        InventoryGridRegion grid,
        IReadOnlySet<(int Column, int Row)> occupied,
        IReadOnlyList<DetectedInventoryItem> existing,
        bool useHybridOcr,
        CancellationToken ct)
    {
        var missing = occupied
            .Where(cell => !IsCellCovered(frame, grid, cell.Column, cell.Row, existing))
            .OrderBy(cell => cell.Row).ThenBy(cell => cell.Column)
            .ToList();
        if (missing.Count == 0) return [];

        var scale = Math.Max(3, _settings.OcrImageScale);
        var sourceBandHeight = Math.Max(18, (int)Math.Round(grid.CellHeight * 0.48));
        var tileWidth = Math.Max(8, (int)Math.Ceiling(grid.CellWidth * scale));
        var tileHeight = Math.Max(8, sourceBandHeight * scale);
        // Wide gutters prevent the detector from merging names from adjacent
        // slots (for example Surv12 + 绿色信号) into one OCR block.
        const int padding = 48;
        var strideWidth = tileWidth + padding * 2;
        var strideHeight = tileHeight + padding * 2;
        // Keep neural-detector inputs below ~1400 px on either side. Wider
        // montages make ONNX Runtime permanently grow its native arena.
        const int maximumTilesPerBatch = 12;
        const int tilesPerRow = 3;
        var results = new List<DetectedInventoryItem>();
        foreach (var candidates in missing.Chunk(maximumTilesPerBatch))
        {
            // Earlier batches can identify a multi-cell item. Its remaining
            // cells no longer need another OCR pass.
            var batch = candidates.Where(cell => !IsCellCovered(
                frame, grid, cell.Column, cell.Row, results)).ToArray();
            if (batch.Length == 0) continue;
            var batchRows = (int)Math.Ceiling(batch.Length / (double)tilesPerRow);
            using var montage = new Bitmap(
                strideWidth * Math.Min(tilesPerRow, batch.Length),
                strideHeight * batchRows,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(montage))
            {
                graphics.Clear(Color.Black);
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                for (var index = 0; index < batch.Length; index++)
                {
                    var (column, row) = batch[index];
                    var left = grid.Bounds.Left + (int)Math.Round(column * grid.CellWidth);
                    var top = grid.Bounds.Top + (int)Math.Round(row * grid.CellHeight);
                    var right = Math.Min(grid.Bounds.Right,
                        grid.Bounds.Left + (int)Math.Round((column + 1) * grid.CellWidth));
                    var bottom = Math.Min(grid.Bounds.Bottom, top + sourceBandHeight);
                    if (right <= left || bottom <= top) continue;
                    var tileColumn = index % tilesPerRow;
                    var tileRow = index / tilesPerRow;
                    graphics.DrawImage(frame.Image,
                        new Rectangle(tileColumn * strideWidth + padding,
                            tileRow * strideHeight + padding, tileWidth, tileHeight),
                        Rectangle.FromLTRB(left, top, right, bottom), GraphicsUnit.Pixel);
                }
            }

            var ocrStarted = Stopwatch.GetTimestamp();
            IReadOnlyList<OcrTextBlock> blocks;
            try
            {
                blocks = useHybridOcr && _ocr is IConfigurableOcrLayoutService configurable
                    ? await configurable.RecognizeBlocksAsync(montage, true, ct)
                    : _ocr is HybridOcrService hybrid
                        ? await hybrid.RecognizeNeuralBlocksAsync(montage, ct)
                        : await _ocr.RecognizeBlocksAsync(montage, ct);
            }
            finally
            {
                Interlocked.Add(ref _ocrTimestampTicks, Stopwatch.GetTimestamp() - ocrStarted);
            }
            var matchingStarted = Stopwatch.GetTimestamp();
            var cells = blocks.Where(block => block.Text.Any(char.IsLetterOrDigit))
                .GroupBy(block => Math.Clamp(
                    ((block.Bounds.Top + block.Bounds.Height / 2) / strideHeight) * tilesPerRow +
                    ((block.Bounds.Left + block.Bounds.Width / 2) / strideWidth),
                    0, batch.Length - 1));
            foreach (var cell in cells)
            {
                var (column, row) = batch[cell.Key];
                var text = string.Join(" ", cell.OrderBy(block => block.Bounds.Left)
                    .Select(block => block.Text));
                if (text.Count(char.IsLetterOrDigit) < 2) continue;
                var (item, score) = _catalog.FindBest(text);
                if (item is null || score < 0.84) continue;
                var confidence = score * 0.8 + cell.Average(block => block.Confidence) * 0.2;
                if (confidence < 0.78) continue;
                results.Add(new(item,
                    CreateItemBounds(frame, grid, column, row, item.Width, item.Height),
                    confidence, grid.Kind, text));
            }
            Interlocked.Add(ref _matchingTimestampTicks,
                Stopwatch.GetTimestamp() - matchingStarted);
        }
        return results;
    }

    private static bool IsCellCovered(
        CapturedRegion frame,
        InventoryGridRegion grid,
        int column,
        int row,
        IReadOnlyList<DetectedInventoryItem> existing)
    {
        var left = grid.Bounds.Left + (int)Math.Round(column * grid.CellWidth);
        var top = grid.Bounds.Top + (int)Math.Round(row * grid.CellHeight);
        var right = grid.Bounds.Left + (int)Math.Round((column + 1) * grid.CellWidth);
        var bottom = grid.Bounds.Top + (int)Math.Round((row + 1) * grid.CellHeight);
        var center = new Point(frame.Origin.X + (left + right) / 2,
            frame.Origin.Y + (top + bottom) / 2);
        return existing.Any(item => item.ScreenBounds.Contains(center));
    }

    private static Rectangle CreateItemBounds(
        CapturedRegion frame,
        InventoryGridRegion grid,
        int rightColumn,
        int row,
        int itemWidth,
        int itemHeight)
    {
        itemWidth = Math.Max(1, itemWidth);
        itemHeight = Math.Max(1, itemHeight);
        var column = rightColumn - itemWidth + 1;
        if (grid.Kind is "已装备胸挂" or "已装备背包")
            (column, row, itemWidth, itemHeight) = (0, 0, 2, 2);
        else if (grid.Kind is "口袋" or "特殊装备栏")
            (column, itemWidth, itemHeight) = (rightColumn, 1, 1);
        else if (grid.Kind == "随身区域")
        {
            // Equipped rigs and backpacks are rendered inside fixed 2x2 slots,
            // regardless of their much larger stash footprint.
            if (rightColumn <= 1 && row <= 1)
                (column, row, itemWidth, itemHeight) = (0, 0, 2, 2);
            else if (rightColumn <= 2 && row is 6 or 7)
                (column, row, itemWidth, itemHeight) = (0, 6, 2, 2);
            // Pockets and special equipment slots are each rendered as one
            // visual slot even when the underlying item occupies more cells.
            else if (row == 4)
                (itemWidth, itemHeight) = (1, 1);
        }
        var normalFits = column >= 0 && column + itemWidth <= grid.VisibleColumns &&
                         row + itemHeight <= grid.VisibleRows;
        var rotatedColumn = rightColumn - itemHeight + 1;
        var rotatedFits = rotatedColumn >= 0 &&
                          rotatedColumn + itemHeight <= grid.VisibleColumns &&
                          row + itemWidth <= grid.VisibleRows;
        var chooseRotated = !normalFits && rotatedFits;
        if (normalFits && rotatedFits && itemWidth != itemHeight)
        {
            var normalInternal = InternalBoundaryEvidence(frame.Image, grid, column, row,
                itemWidth, itemHeight);
            var rotatedInternal = InternalBoundaryEvidence(frame.Image, grid, rotatedColumn, row,
                itemHeight, itemWidth);
            if (Math.Abs(normalInternal - rotatedInternal) >= 1.5)
                chooseRotated = rotatedInternal < normalInternal;
            else
            {
                var normalScore = BorderEvidence(frame.Image, grid, column, row,
                    itemWidth, itemHeight);
                var rotatedScore = BorderEvidence(frame.Image, grid, rotatedColumn, row,
                    itemHeight, itemWidth);
                chooseRotated = rotatedScore > normalScore * 1.08;
            }
        }
        if (chooseRotated)
        {
            (itemWidth, itemHeight) = (itemHeight, itemWidth);
            column = rotatedColumn;
        }
        column = Math.Max(0, column);

        var cellsWide = Math.Min(itemWidth, grid.VisibleColumns - column);
        var cellsHigh = Math.Min(itemHeight, grid.VisibleRows - row);
        var localLeft = grid.Bounds.Left + (int)Math.Round(column * grid.CellWidth);
        var localTop = grid.Bounds.Top + (int)Math.Round(row * grid.CellHeight);
        var localRight = Math.Min(grid.Bounds.Right,
            grid.Bounds.Left + (int)Math.Round((column + cellsWide) * grid.CellWidth));
        var localBottom = Math.Min(grid.Bounds.Bottom,
            grid.Bounds.Top + (int)Math.Round((row + cellsHigh) * grid.CellHeight));
        return Rectangle.FromLTRB(
            frame.Origin.X + localLeft,
            frame.Origin.Y + localTop,
            frame.Origin.X + Math.Max(localLeft + 1, localRight),
            frame.Origin.Y + Math.Max(localTop + 1, localBottom));
    }

    private static double BorderEvidence(
        Bitmap image,
        InventoryGridRegion grid,
        int column,
        int row,
        int width,
        int height)
    {
        var left = (int)Math.Round(grid.Bounds.Left + column * grid.CellWidth);
        var top = (int)Math.Round(grid.Bounds.Top + row * grid.CellHeight);
        var right = (int)Math.Round(grid.Bounds.Left + (column + width) * grid.CellWidth);
        var bottom = (int)Math.Round(grid.Bounds.Top + (row + height) * grid.CellHeight);
        return (VerticalBorderScore(image, left, top, bottom) +
                VerticalBorderScore(image, right, top, bottom) +
                HorizontalBorderScore(image, top, left, right) +
                HorizontalBorderScore(image, bottom, left, right)) / 4d;
    }

    private static double InternalBoundaryEvidence(
        Bitmap image,
        InventoryGridRegion grid,
        int column,
        int row,
        int width,
        int height)
    {
        var left = (int)Math.Round(grid.Bounds.Left + column * grid.CellWidth);
        var top = (int)Math.Round(grid.Bounds.Top + row * grid.CellHeight);
        var right = (int)Math.Round(grid.Bounds.Left + (column + width) * grid.CellWidth);
        var bottom = (int)Math.Round(grid.Bounds.Top + (row + height) * grid.CellHeight);
        var scores = new List<double>();
        for (var offset = 1; offset < width; offset++)
        {
            var x = (int)Math.Round(grid.Bounds.Left + (column + offset) * grid.CellWidth);
            scores.Add(VerticalBorderScore(image, x, top, bottom));
        }
        for (var offset = 1; offset < height; offset++)
        {
            var y = (int)Math.Round(grid.Bounds.Top + (row + offset) * grid.CellHeight);
            scores.Add(HorizontalBorderScore(image, y, left, right));
        }
        return scores.Count == 0 ? double.MaxValue : scores.Average();
    }

    private static double VerticalBorderScore(Bitmap image, int x, int top, int bottom)
    {
        x = Math.Clamp(x, 2, image.Width - 3);
        top = Math.Clamp(top + 4, 0, image.Height - 1);
        bottom = Math.Clamp(bottom - 4, top + 1, image.Height);
        double total = 0;
        var count = 0;
        for (var y = top; y < bottom; y += 3)
        {
            total += Math.Abs(Luma(image.GetPixel(x - 2, y)) -
                              Luma(image.GetPixel(x + 2, y)));
            count++;
        }
        return count == 0 ? 0 : total / count;
    }

    private static double HorizontalBorderScore(Bitmap image, int y, int left, int right)
    {
        y = Math.Clamp(y, 2, image.Height - 3);
        left = Math.Clamp(left + 4, 0, image.Width - 1);
        right = Math.Clamp(right - 4, left + 1, image.Width);
        double total = 0;
        var count = 0;
        for (var x = left; x < right; x += 3)
        {
            total += Math.Abs(Luma(image.GetPixel(x, y - 2)) -
                              Luma(image.GetPixel(x, y + 2)));
            count++;
        }
        return count == 0 ? 0 : total / count;
    }

    private static double Luma(Color color) =>
        color.R * 0.299 + color.G * 0.587 + color.B * 0.114;

    private static TimeSpan TimestampTicksToTimeSpan(long ticks) =>
        TimeSpan.FromSeconds(ticks / (double)Stopwatch.Frequency);

    private static IReadOnlyList<DetectedInventoryItem> RemoveOverlappingDuplicates(
        IReadOnlyList<DetectedInventoryItem> items)
    {
        var kept = new List<DetectedInventoryItem>();
        // Prefer precise lattice-backed results over the broad carried-area
        // fallback when both passes recognized the same visible item.
        foreach (var candidate in items
                     .OrderBy(item => item.GridKind == "随身区域" ? 1 : 0)
                     .ThenByDescending(item => item.Confidence))
        {
            var duplicate = kept.Any(existing =>
                existing.Item.Id.Equals(candidate.Item.Id, StringComparison.OrdinalIgnoreCase) &&
                (OverlapRatio(existing.ScreenBounds, candidate.ScreenBounds) >= 0.35 ||
                 CentersAreNear(existing.ScreenBounds, candidate.ScreenBounds,
                     Math.Max(24, Math.Min(existing.ScreenBounds.Width,
                         candidate.ScreenBounds.Width) * 0.55))));
            if (!duplicate) kept.Add(candidate);
        }
        return kept;
    }

    private static bool CentersAreNear(Rectangle first, Rectangle second, double maximumDistance)
    {
        var firstX = first.Left + first.Width / 2d;
        var firstY = first.Top + first.Height / 2d;
        var secondX = second.Left + second.Width / 2d;
        var secondY = second.Top + second.Height / 2d;
        var dx = firstX - secondX;
        var dy = firstY - secondY;
        return Math.Sqrt(dx * dx + dy * dy) <= maximumDistance;
    }

    private static double OverlapRatio(Rectangle first, Rectangle second)
    {
        var intersection = Rectangle.Intersect(first, second);
        if (intersection.IsEmpty) return 0;
        var intersectionArea = (double)intersection.Width * intersection.Height;
        var smallerArea = Math.Min(
            (double)first.Width * first.Height,
            (double)second.Width * second.Height);
        return smallerArea <= 0 ? 0 : intersectionArea / smallerArea;
    }

    private static bool HasNearbyOccupiedCell(
        IReadOnlySet<(int Column, int Row)> occupied,
        int column,
        int row)
    {
        for (var y = row - 1; y <= row + 1; y++)
        for (var x = column - 1; x <= column + 1; x++)
            if (occupied.Contains((x, y))) return true;
        return false;
    }

    private static bool IsNearbyContaminatedDuplicate(
        DetectedInventoryItem first,
        DetectedInventoryItem second)
    {
        var firstText = NormalizeText(first.RawText);
        var secondText = NormalizeText(second.RawText);
        if (firstText == secondText ||
            !firstText.Contains(secondText, StringComparison.OrdinalIgnoreCase) &&
            !secondText.Contains(firstText, StringComparison.OrdinalIgnoreCase))
            return false;
        var firstCenter = new PointF(
            first.ScreenBounds.Left + first.ScreenBounds.Width / 2f,
            first.ScreenBounds.Top + first.ScreenBounds.Height / 2f);
        var secondCenter = new PointF(
            second.ScreenBounds.Left + second.ScreenBounds.Width / 2f,
            second.ScreenBounds.Top + second.ScreenBounds.Height / 2f);
        var dx = firstCenter.X - secondCenter.X;
        var dy = firstCenter.Y - secondCenter.Y;
        return Math.Sqrt(dx * dx + dy * dy) <= 170;
    }

    private static int EstimateAnchorColumn(
        OcrTextBlock block,
        ItemPrice item,
        double scaleX,
        InventoryGridRegion grid)
    {
        var normalizedBlock = NormalizeText(block.Text);
        var located = new[] { item.Name, item.ShortName }
            .Select(NormalizeText)
            .Where(name => name.Length > 0)
            .Select(name => (Name: name,
                Index: normalizedBlock.IndexOf(name, StringComparison.OrdinalIgnoreCase)))
            .Where(match => match.Index >= 0)
            .OrderByDescending(match => match.Name.Length)
            .FirstOrDefault();
        var right = (double)block.Bounds.Right;
        if (located.Name is not null && normalizedBlock.Length > 0)
        {
            var rightFraction = (located.Index + located.Name.Length) /
                                (double)normalizedBlock.Length;
            right = block.Bounds.Left + block.Bounds.Width * rightFraction;
        }
        var localRight = Math.Max(0, right - Math.Max(2d, scaleX * 4d)) / scaleX;
        return Math.Clamp((int)(localRight / grid.CellWidth), 0, grid.VisibleColumns - 1);
    }

    private static string NormalizeText(string value) =>
        new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static IEnumerable<OcrTextBlock> ExpandTextBlocks(
        IReadOnlyList<OcrTextBlock> blocks)
    {
        foreach (var block in blocks)
        {
            yield return block;
            var tokens = block.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries |
                                               StringSplitOptions.TrimEntries);
            if (tokens.Length <= 1 || block.Bounds.Width < tokens.Length * 12) continue;
            var searchStart = 0;
            foreach (var token in tokens)
            {
                var index = block.Text.IndexOf(token, searchStart,
                    StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                var leftFraction = index / (double)Math.Max(1, block.Text.Length);
                var rightFraction = (index + token.Length) /
                                    (double)Math.Max(1, block.Text.Length);
                var left = block.Bounds.Left + (int)Math.Round(block.Bounds.Width * leftFraction);
                var right = block.Bounds.Left + (int)Math.Round(block.Bounds.Width * rightFraction);
                yield return new OcrTextBlock(token,
                    Rectangle.FromLTRB(left, block.Bounds.Top,
                        Math.Max(left + 1, right), block.Bounds.Bottom),
                    block.Confidence);
                searchStart = index + token.Length;
            }
        }
    }

}

public sealed record InventoryScanTimings(
    TimeSpan Capture,
    TimeSpan GridDetection,
    TimeSpan OccupancyDetection,
    TimeSpan Recognition,
    TimeSpan PostProcessing,
    TimeSpan Ocr,
    TimeSpan Matching)
{
    public static InventoryScanTimings Empty { get; } = new(
        TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero,
        TimeSpan.Zero, TimeSpan.Zero);

    public string ToDisplayText() =>
        $"截图 {Capture.TotalSeconds:0.00} / 网格 {GridDetection.TotalSeconds:0.00} / " +
        $"占用 {OccupancyDetection.TotalSeconds:0.00} / OCR {Ocr.TotalSeconds:0.00} / " +
        $"匹配 {Matching.TotalSeconds:0.00} / 识别总计 {Recognition.TotalSeconds:0.00} / " +
        $"整理 {PostProcessing.TotalSeconds:0.00}秒";
}
