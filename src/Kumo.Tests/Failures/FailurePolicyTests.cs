using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kumo.Tests.Failures;

public sealed class FailurePolicyTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task A_run_stops_once_however_many_workers_hit_the_same_wall()
	{
		await using var services = new ServiceCollection().AddSingleton(TypeRegistry.Create([])).AddKumoSqliteInMemory().BuildServiceProvider();
		await services.MigrateKumoAsync(Token);
		var store = services.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("test", Token);
		var logs = new LogCollector();
		using var logging = LoggerFactory.Create(b => b.AddProvider(logs));
		var policy = new FailurePolicy(new DefaultKumoExceptionHandler(), store, "test", logging.CreateLogger<FailurePolicy>());

		for (var worker = 0; worker < 5; worker++)
		{
			var decision = await policy.DecideAsync(FailureKind.Request, StageRole.Site, "shop", run.Id, new Abstractions.Http.NoLiveProxyException("shop", 3), 1);
			Assert.Equal(FailureAction.Stop, decision.Action);
		}

		Assert.Single(logs.Entries, e => e.Level == LogLevel.Critical);
		Assert.Single(await store.ListFailuresAsync(run.Id, 10, Token));
		await Assert.ThrowsAsync<Abstractions.Http.NoLiveProxyException>(() => policy.Stopped);
	}
}
