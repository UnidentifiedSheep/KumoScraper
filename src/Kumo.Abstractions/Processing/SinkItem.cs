namespace Kumo.Abstractions.Processing;

public readonly record struct SinkItem<T>(T Item, ItemOrigin Origin);
