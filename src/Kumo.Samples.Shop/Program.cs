using Kumo.Running;
using Kumo.Samples.Shop;
using Kumo.Sinks;
using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using var products = new JsonLinesSink<Product>("products.jsonl");

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning).AddFilter("System.Net.Http", LogLevel.Warning);
builder.Services
	.AddKumoSqlite("shop.db")
	.AddKumo(k => k
		.AddPipeline(ShopPipeline.Name, p => ShopPipeline.Configure(p, products))
		.RunOnStart(ShopPipeline.Name, o => o.StopApplicationWhenDone = true));

using var host = builder.Build();
await host.Services.MigrateKumoAsync();

// Ctrl+C stops the run; the next start resumes it.
await host.RunAsync();
