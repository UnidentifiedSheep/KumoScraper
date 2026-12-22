namespace Kumo.Storage.EntityFramework;

internal static class Ticks
{
	public static DateTimeOffset ToTime(long ticks) => new(ticks, TimeSpan.Zero);

	public static DateTimeOffset? ToTime(long? ticks) => ticks is { } value ? ToTime(value) : null;
}
