namespace Kumo.Abstractions.Storage;

/// <param name="Type">Registered type name of the payload.</param>
public sealed record NewJournalEntry(string Type, ReadOnlyMemory<byte> Payload, EntryRef? Parent = null);
