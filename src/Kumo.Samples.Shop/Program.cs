using Kumo.Running;
using Kumo.Samples.Shop;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using var products = new JsonLinesSink<Product>("products.jsonl");

var services = new ServiceCollection()
	.AddKumoSqlite("shop.db")
	.AddKumo(k => k.AddPipeline(ShopPipeline.Name, p => ShopPipeline.Configure(p, products)));

await using var provider = services.BuildServiceProvider();
await provider.MigrateKumoAsync();

var run = await provider.GetRequiredService<IKumoRunner>().RunAsync(ShopPipeline.Name);
Console.WriteLine($"Run {run.Id}: {run.Status}, products in products.jsonl");
