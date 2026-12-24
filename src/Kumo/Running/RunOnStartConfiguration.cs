using System.Globalization;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Microsoft.Extensions.Configuration;

namespace Kumo.Running;

/// <summary>Configuration over what <c>RunOnStart</c> set in code, so a trial run or a reprocess needs no change of code.</summary>
internal static class RunOnStartConfiguration
{
	public const string Section = "Kumo:RunOnStart";

	public static void Apply(RunOnStartOptions start, IConfiguration? configuration, TypeRegistry types)
	{
		var section = configuration?.GetSection($"{Section}:{start.Pipeline}");
		if (section is null || !section.Exists())
			return;

		if (Bool(section, nameof(RunOnStartOptions.ResumeUnfinished)) is { } resume)
			start.ResumeUnfinished = resume;

		if (Bool(section, nameof(RunOnStartOptions.ReleaseLeases)) is { } release)
			start.ReleaseLeases = release;

		if (Bool(section, nameof(RunOnStartOptions.StopApplicationWhenDone)) is { } stop)
			start.StopApplicationWhenDone = stop;

		if (Int(section, nameof(RunOnStartOptions.MaxRequests)) is { } max)
			start.MaxRequests = max;

		foreach (var limit in section.GetSection(nameof(RunOnStartOptions.Limits)).GetChildren())
			start.Limit(PageType(types, limit.Path, limit.Key), Int(limit.Path, limit.Value) ?? throw Invalid(limit.Path, limit.Value));

		var from = section[nameof(RunOnStartOptions.ReprocessFrom)];
		if (Bool(section, "Reprocess") == true || !string.IsNullOrWhiteSpace(from))
			start.Reprocess(string.IsNullOrWhiteSpace(from) ? null : from);
	}

	// By class name or by registry name.
	private static Type PageType(TypeRegistry types, string path, string name)
	{
		var matches = types.Types.Where(t => typeof(Page).IsAssignableFrom(t) && (t.Name == name || types.NameOf(t) == name)).ToList();
		return matches.Count == 1
			? matches[0]
			: throw new InvalidOperationException(matches.Count == 0
				? $"{path}: no page type '{name}' in the pipelines."
				: $"{path}: '{name}' names {matches.Count} page types; use the registry name.");
	}

	private static bool? Bool(IConfigurationSection section, string key)
		=> section[key] is { } value ? bool.TryParse(value, out var parsed) ? parsed : throw Invalid($"{section.Path}:{key}", value) : null;

	private static int? Int(IConfigurationSection section, string key) => Int($"{section.Path}:{key}", section[key]);

	private static int? Int(string path, string? value)
		=> value is null ? null : int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : throw Invalid(path, value);

	private static InvalidOperationException Invalid(string path, string? value) => new($"{path}: '{value}' is not a valid value.");
}
