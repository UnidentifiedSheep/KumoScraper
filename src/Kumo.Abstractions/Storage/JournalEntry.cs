namespace Kumo.Abstractions.Storage;

/// <param name="Seq">Starts at 1 in every stage.</param>
public sealed record JournalEntry(long Seq, string Type, ReadOnlyMemory<byte> Payload, EntryRef? Parent);
