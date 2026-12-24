using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Storage.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Cli;

/// <summary>The <c>kumo</c> tool: looks into a Kumo SQLite database without the pipeline's types, never writes to it.</summary>
public static class KumoCli
{
	public const string Usage = """
		kumo runs <db> [--pipeline <name>] [--limit <n>]
		kumo stats <db> <run>
		kumo requests <db> <run> [--status Pending|Leased|Done|Rejected|Failed] [--site <name>] [--limit <n>]
		kumo failures <db> <run> [--limit <n>]
		kumo pages <db> <run> [--stage <site:PageType>] [--limit <n>] [--export <dir>]
		kumo items <db> <run> --stage <step> [--limit <n>]

		<run> is a run id or its first characters.
		""";

	/// <returns>0 done, 1 failed, 2 not understood.</returns>
	public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(args);
		ArgumentNullException.ThrowIfNull(output);
		ArgumentNullException.ThrowIfNull(error);

		if (!Arguments.TryParse(args, out var arguments) || arguments.Positional.Count < 2)
		{
			await error.WriteLineAsync(Usage).ConfigureAwait(false);
			return 2;
		}

		var database = arguments.Positional[1];
		if (!File.Exists(database))
		{
			await error.WriteLineAsync($"No database '{database}'.").ConfigureAwait(false);
			return 1;
		}

		await using var services = new ServiceCollection()
			.AddSingleton(TypeRegistry.Create([]))
			.AddKumoSqlite(database)
			.BuildServiceProvider();
		var context = await services.GetRequiredService<IDbContextFactory<KumoDbContext>>().CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
		await using (context.ConfigureAwait(false))
		{
			if ((await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any())
			{
				await error.WriteLineAsync($"'{database}' is from an older Kumo; let the application migrate it first.").ConfigureAwait(false);
				return 1;
			}

			try
			{
				var inspection = new Inspection(context, output);
				return arguments.Positional[0] switch
				{
					"runs" => await inspection.RunsAsync(arguments.Option("pipeline"), arguments.Limit(20), cancellationToken).ConfigureAwait(false),
					"stats" when arguments.Positional.Count == 3
						=> await inspection.StatsAsync(arguments.Positional[2], cancellationToken).ConfigureAwait(false),
					"requests" when arguments.Positional.Count == 3 && arguments.Status() is var (known, status) && known
						=> await inspection.RequestsAsync(arguments.Positional[2], status, arguments.Option("site"), arguments.Limit(50), cancellationToken).ConfigureAwait(false),
					"failures" when arguments.Positional.Count == 3
						=> await inspection.FailuresAsync(arguments.Positional[2], arguments.Limit(50), cancellationToken).ConfigureAwait(false),
					"pages" when arguments.Positional.Count == 3
						=> await inspection.PagesAsync(arguments.Positional[2], arguments.Option("stage"), arguments.Limit(arguments.Option("export") is null ? 20 : int.MaxValue), arguments.Option("export"), cancellationToken).ConfigureAwait(false),
					"items" when arguments.Positional.Count == 3 && arguments.Option("stage") is { } stage
						=> await inspection.ItemsAsync(arguments.Positional[2], stage, arguments.Limit(20), cancellationToken).ConfigureAwait(false),
					_ => await UsageAsync(error).ConfigureAwait(false),
				};
			}
			catch (InspectionException e)
			{
				await error.WriteLineAsync(e.Message).ConfigureAwait(false);
				return 1;
			}
		}
	}

	private static async Task<int> UsageAsync(TextWriter error)
	{
		await error.WriteLineAsync(Usage).ConfigureAwait(false);
		return 2;
	}

	/// <summary>Words, then <c>--name value</c> pairs.</summary>
	private sealed class Arguments
	{
		private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);

		public List<string> Positional { get; } = [];

		public static bool TryParse(string[] args, out Arguments arguments)
		{
			arguments = new Arguments();
			for (var index = 0; index < args.Length; index++)
			{
				if (!args[index].StartsWith("--", StringComparison.Ordinal))
				{
					arguments.Positional.Add(args[index]);
					continue;
				}

				if (index + 1 >= args.Length)
					return false;

				arguments._options[args[index][2..]] = args[++index];
			}

			return true;
		}

		public string? Option(string name) => _options.GetValueOrDefault(name);

		public int Limit(int fallback) => int.TryParse(Option("limit"), out var limit) && limit > 0 ? limit : fallback;

		public (bool Known, RequestStatus? Status) Status()
			=> Option("status") is not { } status ? (true, null)
				: Enum.TryParse<RequestStatus>(status, ignoreCase: true, out var parsed) ? (true, parsed)
				: (false, null);
	}
}
