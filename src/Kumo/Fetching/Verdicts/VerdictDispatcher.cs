using System.Collections.Frozen;
using Kumo.Abstractions.Http;

namespace Kumo.Fetching.Verdicts;

/// <summary>Hands an attempt to the handler of its verdict; the handlers come from the container.</summary>
internal sealed class VerdictDispatcher
{
	private readonly FrozenDictionary<ResponseVerdictKind, IVerdictHandler> _handlers;

	/// <exception cref="ArgumentException">A verdict has no handler, or more than one.</exception>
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
