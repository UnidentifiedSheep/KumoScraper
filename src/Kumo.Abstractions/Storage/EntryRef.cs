namespace Kumo.Abstractions.Storage;

public readonly record struct EntryRef(string Stage, long Seq);
