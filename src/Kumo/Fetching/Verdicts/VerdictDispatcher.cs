using System.Collections.Frozen;
using Kumo.Abstractions.Http;

namespace Kumo.Fetching.Verdicts;

internal sealed class VerdictDispatcher
{
	private readonly FrozenDictionary<ResponseVerdictKind, IVerdictHandler> _handlers;

	public VerdictDispatcher(IEnumerable<IVerdictHandler> handlers)
	{
		ArgumentNullException.ThrowIfNull(handlers);

		var list = handlers.ToList();
		var duplicates = list.GroupBy(h => h.Kind).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
		var missing = Enum.GetValues<ResponseVerdictKind>().Except(list.Select(h => h.Kind)).ToList();

		if (duplicates.Count > 0 || missing.Count > 0)
			throw new ArgumentException(
				$"Every verdict needs exactly one handler; duplicated: [{string.Join(", ", duplicates)}], missing: [{string.Join(", ", missing)}].",
				nameof(handlers));

		_handlers = list.ToFrozenDictionary(h => h.Kind);
	}

	public Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
		=> _handlers[attempt.Verdict.Kind].HandleAsync(attempt, cancellationToken);
}
