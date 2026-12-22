namespace Kumo.Abstractions.Storage;

/// <summary>A journal entry: stage and sequence number within it.</summary>
public readonly record struct EntryRef(string Stage, long Seq);
