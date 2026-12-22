namespace Kumo.Abstractions.Storage;

public sealed record NewJournalEntry(string Type, ReadOnlyMemory<byte> Payload, EntryRef? Parent = null);
