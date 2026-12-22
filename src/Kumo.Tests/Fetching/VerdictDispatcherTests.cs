using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Tests.Fetching;

public sealed class VerdictDispatcherTests
{
	[Fact]
	public void Container_has_one_handler_for_every_verdict()
	{
		using var services = new ServiceCollection()
			.AddSingleton(TypeRegistry.Create([]))
			.AddKumoSqliteInMemory()
			.AddKumoFetching()
			.AddKumoFetching()
			.BuildServiceProvider();

		var handlers = services.GetServices<IVerdictHandler>().ToList();

		Assert.Equal(Enum.GetValues<ResponseVerdictKind>().Order(), handlers.Select(h => h.Kind).Order());
		Assert.NotNull(services.GetRequiredService<VerdictDispatcher>());
	}

	[Fact]
	public void Missing_or_duplicated_handler_fails_at_construction()
	{
		IVerdictHandler[] all = [.. Enum.GetValues<ResponseVerdictKind>().Select(k => new Stub(k))];

		var missing = Assert.Throws<ArgumentException>(() => new VerdictDispatcher(all.Skip(1)));
		var duplicated = Assert.Throws<ArgumentException>(() => new VerdictDispatcher([.. all, new Stub(ResponseVerdictKind.Fail)]));

		Assert.Contains("missing: [Accept]", missing.Message, StringComparison.Ordinal);
		Assert.Contains("duplicated: [Fail]", duplicated.Message, StringComparison.Ordinal);
	}

	private sealed class Stub(ResponseVerdictKind kind) : IVerdictHandler
	{
		public ResponseVerdictKind Kind => kind;

		public Task HandleAsync(Attempt attempt, CancellationToken cancellationToken) => Task.CompletedTask;
	}
}
