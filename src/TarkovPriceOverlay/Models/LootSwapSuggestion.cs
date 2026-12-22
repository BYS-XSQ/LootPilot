namespace TarkovPriceOverlay.Models;

public sealed record LootSwapSuggestion(
    int Number,
    DetectedInventoryItem Take,
    DetectedInventoryItem Drop,
    int TakeValue,
    int DropValue,
    int Gain);
