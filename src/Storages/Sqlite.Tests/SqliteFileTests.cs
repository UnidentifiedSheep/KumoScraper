using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite.Tests;

public sealed class SqliteFileTests : IDisposable
{
	private readonly string _path = Path.Combine(Path.GetTempPath(), $"kumo-{Guid.NewGuid():N}.db");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Reads_do_not_wait_for_an_open_transaction()
	{
		await using var services = await SqliteServices.CreateAsync(TypeRegistry.Create([typeof(TestPage)]), path: _path);
		var store = services.GetRequiredService<IKumoStore>();
		var run = await store.CreateRunAsync("shop", Token);

		await using var open = await store.BeginAsync(run.Id, Token);
		await open.EnqueueAsync("shop", [new NewRequest(Request.Get<TestPage>("https://shop.test/p/1"))], Token);

		Assert.Equal(run.Id, (await store.GetRunAsync(run.Id, Token).WaitAsync(TimeSpan.FromSeconds(5), Token))!.Id);
		Assert.Equal(0, (await store.CountAsync(run.Id, "shop", Token).WaitAsync(TimeSpan.FromSeconds(5), Token)).Pending);
	}

	[Fact]
	public async Task Data_survives_reopening_the_file()
	{
		var types = TypeRegistry.Create([typeof(TestPage)]);
		Guid runId;
		string key;

		await using (var services = await SqliteServices.CreateAsync(types, path: _path))
		{
			var store = services.GetRequiredService<IKumoStore>();
			runId = (await store.CreateRunAsync("shop", Token)).Id;
			await using (var tx = await store.BeginAsync(runId, Token))
			{
				await tx.EnqueueAsync("shop", [new NewRequest(Request.Get<TestPage>("https://shop.test/p/1"))], Token);
				await tx.CommitAsync(Token);
			}

			key = await services.GetRequiredService<IRawStore>().PutAsync(runId, "<html/>"u8.ToArray(), Token);
		}

		await using (var services = await SqliteServices.CreateAsync(types, path: _path))
		{
			var store = services.GetRequiredService<IKumoStore>();

			Assert.Equal(runId, (await store.FindUnfinishedRunAsync("shop", Token))?.Id);
			Assert.Equal(1, (await store.CountAsync(runId, "shop", Token)).Pending);
			Assert.Equal("<html/>"u8.ToArray(), (await services.GetRequiredService<IRawStore>().GetAsync(key, Token)).ToArray());
		}
	}

	[Fact]
	public async Task Disposing_the_container_releases_the_file()
	{
		await using (var services = await SqliteServices.CreateAsync(TypeRegistry.Create([]), path: _path))
			await services.GetRequiredService<IKumoStore>().CreateRunAsync("shop", Token);

		Assert.Empty(OpenHandles());
	}

	public void Dispose()
	{
		foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*"))
			File.Delete(file);
	}

	// Linux only; elsewhere the check is skipped.
	private IEnumerable<string> OpenHandles()
		=> Directory.Exists("/proc/self/fd")
			? Directory.GetFiles("/proc/self/fd").Where(fd => LinkTarget(fd)?.StartsWith(_path, StringComparison.Ordinal) == true)
			: [];

	private static string? LinkTarget(string path)
	{
		try
		{
			return new FileInfo(path).LinkTarget;
		}
		catch (IOException)
		{
			return null;
		}
	}

	private sealed class TestPage : Page;
}
