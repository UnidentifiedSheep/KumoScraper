using Kumo.Abstractions.Storage;

namespace Kumo.Storage.EntityFramework;

internal static class EntryRefs
{
	public static EntryRef? From(string? stage, long? seq) => stage is null ? null : new EntryRef(stage, seq ?? 0);
}
