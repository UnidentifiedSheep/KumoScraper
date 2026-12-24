# KumoScraper

Targeted web scraping for .NET: typed pages, processors and pipelines that survive restarts.

You describe **what a page is** (a class with properties over its HTML or JSON), **where to go next**
(navigators) and **what to extract** (processors). Kumo fetches politely, keeps every response and every
intermediate result in a database, and can resume a stopped run or reprocess stored pages without the network.

> **Alpha.** The API may still change between versions.

## Packages

| Package | What it is |
|---|---|
| `KumoScraper` | The engine: pipelines, fetching, rate limits, retries, runner, HTML and JSON pages, file sinks |
| `KumoScraper.Abstractions` | Contracts only: `Request`, `Page`, `IProcessor`, `ISink`, storage interfaces |
| `KumoScraper.Storage.Sqlite` | Storage in a SQLite file or in memory |
| `KumoScraper.Storage.EntityFramework` | Shared EF Core storage (comes with the SQLite package) |
| `KumoScraper.Testing` | Build pages from saved files to test pages, navigators and processors without network |
| `KumoScraper.Cli` | The `kumo` tool: runs, stats, requests, failures, journals and stored pages of a SQLite database |

```bash
dotnet add package KumoScraper --prerelease
dotnet add package KumoScraper.Storage.Sqlite --prerelease
```

Requires .NET 10. Assemblies and namespaces are `Kumo.*`:

| Namespace | What you use from it |
|---|---|
| `Microsoft.Extensions.DependencyInjection` | `AddKumo`, `AddKumoSqlite`, `MigrateKumoAsync` |
| `Kumo.Running` | `IKumoRunner`, `KumoOptions`, `ResumeOptions` |
| `Kumo.Pipelines` | `IPipelineDefinition`, `PipelineBuilder`, `StepOptions` |
| `Kumo.Pages.Html`, `Kumo.Pages.Json` | `HtmlPage`, `JsonPage<T>`, `RequiredText`, `Links`… |
| `Kumo.Fetching` | `SiteOptions`, `DefaultResponseClassifier`, `DomainRateLimiterOptions` |
| `Kumo.Sinks` | `JsonLinesSink<T>`, `CsvSink<T>`, `ItemSink<T>`, `FileSink<T>` |
| `Kumo.Abstractions.Http` | `Request`, `Response`, `IResponseClassifier`, `ResponseVerdict` |
| `Kumo.Abstractions.Pages` | `Page` |
| `Kumo.Abstractions.Processing` | `IProcessor`, `ContextProcessor`, `ISink`, `SinkItem`, `ItemOrigin` |
| `Kumo.Abstractions.Failures` | `IKumoExceptionHandler`, `FailureDecision` |

## Quick start

### 1. Pages

A page type knows how to read one kind of page: its selectors, its layout. The HTML is parsed on the first
property you read, so a page whose properties nobody reads is never parsed.

```csharp
using Kumo.Pages.Html;

public sealed class ListingPage : HtmlPage
{
    public string Category => Document.RequiredText("h1.page-header");

    public IEnumerable<string> ProductLinks => Document.Links(".thumbnail a.title");

    public string? NextPage => Document.Link("a.page-link[rel=next]");
}

public sealed class ProductPage : HtmlPage
{
    public string Title => Document.RequiredText(".caption .title");

    public decimal Price => Document.RequiredNumber(".caption .price");

    // the listing this product was found on
    public string? Category => ParentAs<ListingPage>()?.Category;
}
```

`RequiredText` / `RequiredNumber` throw `MissingElementException` when the layout changed, so a broken
page shows up in the run's failures instead of as empty data. For JSON APIs derive from `JsonPage<T>`.

### 2. Navigators: where to go next

A navigator turns a page into requests. Relative links are resolved against the page.

```csharp
using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;

public sealed class ListingLinks : IProcessor<ListingPage, Request>
{
    public async IAsyncEnumerable<Request> ProcessAsync(ListingPage page, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var href in page.ProductLinks)
            yield return Request.Get<ProductPage>(href);

        if (page.NextPage is { } next)
            yield return Request.Get<ListingPage>(next);

        await Task.CompletedTask;
    }
}
```

The page type in `Request.Get<TPage>` decides which page class the response becomes and which steps see it.
The same request is never fetched twice within a run.

### 3. Processors: what to extract

```csharp
public sealed record Product(string Title, decimal Price, string? Category, string Url);

public sealed class ProductProcessor : IProcessor<ProductPage, Product>
{
    public async IAsyncEnumerable<Product> ProcessAsync(ProductPage page, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new Product(page.Title, page.Price, page.Category, page.Url.ToString());
        await Task.CompletedTask;
    }
}
```

Processors, navigators and sinks are created from DI, so they can take services in their constructors.

#### Why a processor, if the page already has the values?

Take one part page:

```html
<h1>Brake pad set</h1>
<span class="sku">SEM-007</span>
<span class="price">€ 1.234,50</span>
<table class="oem">
  <tr><td>MAN</td><td>81.50820-6043</td></tr>
  <tr><td>MERCEDES</td><td>A 001 420 30 20</td></tr>
</table>
```

The **page** only knows where things are on it; it reads them as the site shows them:

```csharp
public sealed class PartPage : HtmlPage
{
    public string Sku => Document.RequiredText(".sku");
    public string? PriceText => Document.QuerySelector(".price")?.TextContent;
    public IEnumerable<(string Brand, string Number)> Oem
        => Document.QuerySelectorAll("table.oem tr").Select(r => (r.Children[0].TextContent, r.Children[1].TextContent));
}
```

The **processor** does the work a page cannot: it normalizes, checks the values against your own data
through services from DI, enriches them and decides what is not worth keeping:

```csharp
public sealed record CrossReference(Guid PartId, string Sku, string Brand, string OemNumber, decimal PriceUsd);

public sealed class CrossReferences(
    IBrandDirectory brands,      // "MERCEDES", "Mercedes-Benz", "DB" → one brand
    IPartCatalog catalog,        // your parts, by brand and OEM number
    ICurrencyRates rates) : IProcessor<PartPage, CrossReference>
{
    public async IAsyncEnumerable<CrossReference> ProcessAsync(PartPage page, [EnumeratorCancellation] CancellationToken ct)
    {
        var usd = await rates.ToUsdAsync(ParseEuro(page.PriceText), ct);

        foreach (var (brandText, numberText) in page.Oem)
        {
            var brand = await brands.ResolveAsync(brandText, ct);
            var number = new string([.. numberText.Where(char.IsLetterOrDigit)]).ToUpperInvariant();

            // a number nobody of ours sells is not worth a record
            if (await catalog.FindAsync(brand, number, ct) is not { } part)
                continue;

            yield return new CrossReference(part.Id, page.Sku, brand, number, usd);
        }
    }

    private static decimal ParseEuro(string? text)
        => decimal.Parse(text?.TrimStart('€', ' ') ?? throw new FormatException("no price"), NumberStyles.Number, CultureInfo.GetCultureInfo("de-DE"));
}
```

A processor may call anything, not only to read: notify a service, push a metric, hit a webhook. Keep in mind
that it may run again for the same page (a retry, a restart after a crash, a reprocess), and that by default
a failing processor skips the page. So:

- a side effect you do not mind sending twice or losing (a metric, "saw part X") fits in the processor;
- one that must arrive, and preferably once (an order, an event for another system), belongs in a **sink**:
  it retries by default, gets batches and an `Origin.Key` to deduplicate;
- "the run went fine" is a sink's `CompleteAsync` (once, and only on success) or your code after `RunAsync`.

To make such calls idempotent, derive from `ContextProcessor<TIn, TOut>`: it also gets a `ProcessContext`
with where its input came from. `context.Key` is the same on a retry and after a crash, and for a step over
pages even when the step is reprocessed:

```csharp
public sealed class NewPartAlerts(IAlertService alerts, IPartCatalog catalog) : ContextProcessor<PartPage, PartSeen>
{
    public override async IAsyncEnumerable<PartSeen> ProcessAsync(
        PartPage page, ProcessContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        if (await catalog.FindBySkuAsync(page.Sku, ct) is null)
            await alerts.SendAsync(new Alert(page.Sku, "new part"), idempotencyKey: context.Key, ct);

        yield return new PartSeen(page.Sku);
    }
}
```

`context.Attempt` tells a retry from the first try; `Pipeline` and `Step` are there for logs. Navigators can
derive from it too. In a unit test, call `ProcessAsync(page, new ProcessContext(...), ct)` with a context of
your own.

```csharp
shop.Process<CrossReferences, CrossReference>()
    .SaveTo<CrossReferenceApi>(o => o.Batch(200));     // POSTs batches to your service
```

From the page above, with both OEM numbers in your catalog:

```
PartId                                Sku      Brand     OemNumber    PriceUsd
3f2c…  (your MAN part)                SEM-007  MAN       81508206043  1345.61
9a71…  (your Mercedes-Benz part)      SEM-007  MERCEDES  A0014203020  1345.61
```

What this buys you:

- **Fix the logic, not the crawl.** A brand mapping was wrong? Fix it and run
  `ReprocessAsync(runId, from: nameof(CrossReferences))`: the records are rebuilt from the stored pages,
  the site is not fetched again.
- **A failure costs one page of one step.** A price the parser does not understand, or a catalog that timed
  out, puts that page in the run's failures; other pages and other steps go on.
- **Several readings of the same pages.** Another processor over `PartPage` (say, price history) is a step of
  its own, with its own offset, failures and reprocessing.
- **The page stays a thin map of the layout**, easy to fix when the site changes, and testable on a saved file.

#### Raw responses

Every page also carries what came over the wire: `page.Response` (status, headers, final URL after
redirects, fetch time, the request) and `page.Body` (the bytes). For a processor that needs nothing parsed,
derive the page type from `Page` itself:

```csharp
public sealed class Pdf : Page;     // no parser: Body is the raw file

public sealed class PdfArchive : IProcessor<Pdf, StoredFile>
{
    public async IAsyncEnumerable<StoredFile> ProcessAsync(Pdf page, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new StoredFile(page.Url.ToString(), page.Response.Headers.GetValueOrDefault("Content-Type"), page.Body.ToArray());
        await Task.CompletedTask;
    }
}
```

### 4. The pipeline

```csharp
using Kumo.Pipelines;
using Kumo.Sinks;

public sealed class ShopPipeline : IPipelineDefinition
{
    // stored with the runs: keep it when you rename the class
    public string StableName => "shop";

    public void Define(PipelineBuilder p)
    {
        var shop = p.Site("shop", s => s.Start<ListingPage>("https://shop.example/laptops"));

        shop.Navigate<ListingLinks>();

        shop.Process<ProductProcessor, Product>()
            .SaveTo(new CsvSink<Product>("products.csv"));
    }
}
```

`AddPipeline<ShopPipeline>()` creates the definition from DI when the pipelines are first needed (the host
starts, the first run), so its constructor can take configuration, options or other singletons:

```csharp
public sealed class ShopPipeline(IConfiguration configuration) : IPipelineDefinition
{
    public string StableName => "shop";

    public void Define(PipelineBuilder p)
        => p.Site("shop", s =>
            {
                s.Start<ListingPage>(configuration["Shop:Start"]!);
                s.HostRate = Rate.PerSecond(configuration.GetValue("Shop:Rps", 1.0));
            })
            .Process<ProductProcessor, Product>()
            .SaveTo(new CsvSink<Product>(configuration["Shop:Output"] ?? "products.csv"));
}
```

A mistake in a definition (a name used twice, a missing service) stops the application at start.

### 5. Run it

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services
    .AddKumoSqlite("shop.db")
    .AddKumo(k => k
        .AddPipeline<ShopPipeline>()
        .RunOnStart<ShopPipeline>(o => o.StopApplicationWhenDone = true));

using var host = builder.Build();
await host.Services.MigrateKumoAsync();
await host.RunAsync();   // Ctrl+C stops the run; the next start resumes it
```

With several pipelines on start, `StopApplicationWhenDone` stops the application once all of them are done.
A cancelled run throws `OperationCanceledException` and stays `Cancelled` in the store; in your own code
`runner.RunOrResumeAsync<ShopPipeline>()` does what `RunOnStart` does: it goes on with the latest run unless that
one is completed (or no longer readable with your types), else starts a new one.

While a run goes on, a progress line is logged every minute (`KumoOptions.ProgressInterval`; zero turns it off):

```
Run 7f3a… of shop: 00:02:30; shop 1840 done, 9090 ready, 120 waiting (next in 4m 12s), 2 leased, 3 failed, proxies 7 alive 2 resting 1 dead, shop.example 340 ms; 4.9 rps, at least 31m 05s left; items: ProductProcessor 1838, BodyFilesSink<ImagePage> 612 written; failures 3.
Run 7f3a… of shop by page type: shop: ListingPage 40 done 0 left, ProductPage 1200 done 2100 left, ImagePage 600 done 7110 left.
Run 7f3a… of shop reasons: waiting country restriction ×115, failed TimeoutException: No response from … ×3.
```

- *ready* are due now, *waiting* wait for a retry or after a block; the time left counts only what is queued now.
- The proxies and the answer time per host come from the running fetchers; the line by page type appears when
  a site has more than one, the reasons when there are any.
- Reasons are told without the proxy and the attempts, so alike ones group.

The summary at the end gives the time of this execution (of a resumed or reprocessed run also the time since it
began) and the most frequent reasons. `GetStatsAsync` has all of it: `Sites`, `ByPageType`, `Reasons`, `Steps`.

Without a host, ask for the runner yourself:

```csharp
using Kumo.Running;
using Microsoft.Extensions.DependencyInjection;

await using var provider = new ServiceCollection()
    .AddKumoSqlite("shop.db")
    .AddKumo(k => k.AddPipeline<ShopPipeline>())
    .BuildServiceProvider();
await provider.MigrateKumoAsync();

var runner = provider.GetRequiredService<IKumoRunner>();
var run = await runner.RunAsync<ShopPipeline>();
```

## How it works

- **Sites and queues.** Each site has its own queue in the database, its own HTTP settings and rate limits.
  Requests are leased, so a crashed process loses nothing: its leases expire and the requests come back.
- **Journals.** Every fetched page and every item a processor produces is appended to a journal; each step
  reads its source journal from its own offset. A step's output and its offset are committed together.
- **Waiting or streaming.** By default a step starts when its source is complete (the whole site is crawled,
  the previous step is done). `o => o.Streaming()` makes it take entries as they arrive; `p.Streaming()`
  makes that the default for the whole pipeline, and `o => o.Waiting()` brings a step back to waiting.
- **Delivery to sinks is at-least-once.** After a crash a batch may be written again with the same
  `ItemOrigin.Key`, so write with an upsert.

## Common tasks

### Steps

```csharp
shop.Process<ProductProcessor, Product>(o => o
    .Named("products-v2")       // stable step name; also [KumoStep("...")] on the class
    .WithParents(2)             // load the parent and grandparent pages
    .Streaming()
    .Parallelism(4));           // four workers, each on its share of the journal

p.Streaming();                  // every step of the pipeline streams unless it says o.Waiting()

// small steps as lambdas; a name is required
shop.Select("prices", (ProductPage page) => new Price(page.Title, page.Price))
    .Where("cheap", price => price.Value < 100)
    .SaveTo(new CsvSink<Price>("cheap.csv"));
```

### Data on a request

A request can carry data of your own to the page it brings, like Scrapy's `meta`:

```csharp
yield return Request.Get<ImagePage>(product.ImageUrl).With("sku", product.Sku);

// later, on the page: in a processor, a navigator or a sink
var sku = page.Meta["sku"];
```

The data is stored with the request, so it survives restarts and reprocessing. It is not part of the
request's identity: the same URL with other data is the same request, and the first one wins.

### A site fed by another step

```csharp
var links = p.Site("catalog", s => s.Start<CatalogPage>(url)).Select("links", (CatalogPage c) => new Link(c.Url));

p.Site("cards")
    .StartFrom(links, l => Request.Get<CardPage>(l.Href))
    .Process<CardProcessor, Card>()
    .SaveTo(cards);
```

### Sites: politeness, retries, blocks

```csharp
using Kumo.Abstractions.Http;
using Kumo.Fetching;

p.Site("shop", s =>
{
    s.Start(Request.Post<SearchPage>(                      // any request, e.g. a POST to an API
        "https://shop.example/api/search", """{"page":1}"""u8.ToArray(), "application/json"));
    s.HostRate = Rate.PerSecond(2);        // to one host; jittered ±10% by default, WithJitter(0) for an even pace
    s.HostConcurrency = 2;                 // requests to one host at once
    s.ProxyRate = Rate.PerMinute(20);      // through one proxy to one host; a block then pauses only that proxy
    s.ProxyConcurrency = 4;                // through one proxy at once, to any host; workers beyond what proxies take are not started
    s.AdaptiveProxyConcurrency = true;     // a proxy that misses an answer gets half as many, each answer one back
    s.Workers = 4;                         // requests of this site in progress at once (not what a host sees)
    s.QueueOrder = QueueOrder.ChildrenFirst;  // the default: a card's JSON and images right after the card; Fifo: as queued
    s.MaxRequestsOf<SearchPage>(2);        // a trial run: 2 listing pages and everything under them
    s.MaxRequests = 500;                   // and no more than 500 requests in all; the rest are dropped
    s.Timeout = TimeSpan.FromSeconds(30);
    s.Headers["Accept-Language"] = "en";   // over the browser set sent by default (User-Agent, Accept, Accept-Language)
    s.BrowserHeaders = false;              // send only the headers you set
    s.SetProxies("proxies.json");          // [{ "address": "http://1.2.3.4:8080", "user": "u", "password": "p" }]
    s.CheckProxies("https://shop.example/robots.txt");  // dead proxies stay out of the rotation
    s.SetUserAgents("agents.json");        // ["Mozilla/5.0 ...", ...]
    s.UseClassifier<DefaultResponseClassifier>()  // a chain of your own replaces the defaults: put them first to keep them
     .UseClassifier<CaptchaIsBlock>();
});

// defaults for sites that set no limits
builder.Services.AddSingleton(new DomainRateLimiterOptions { MinDelay = TimeSpan.FromSeconds(1), MaxConcurrencyPerHost = 2 });
```

For a trial run, a limit per page type gives a slice from top to bottom: `MaxRequestsOf<SearchPage>(2)`
fetches two listings and every card and image under them. `MaxRequests` alone counts in the order requests
are queued, so a first listing that links 500 more listings fills it with listings. A request already let in
(a card linked from two listings) takes no second place.

`CheckProxies` checks each proxy with a GET of the URL you give before it joins the rotation: any answer counts,
except 407 and 5xx, which a proxy gives when it cannot get through. A run starts with the first live proxy, the
rest join as they pass. A proxy that later gives no response is out until it passes a check again; dead ones
are checked again after 1 minute, then 2, 4… up to 30. When no proxy is alive and no check could still bring
one in, requests wait up to `WaitForLive` (5 minutes) while the dead ones are checked again every `Recheck`;
if none comes back, the run fails with `NoLiveProxyException` (logged once) — at the start or in the middle.
A check goes the way the site's requests go: through its interceptors and HTTP handlers, with its headers and
user agent. The checks go past the host limits, so with the target site as the URL keep `Concurrency` low:

```csharp
s.CheckProxies("https://shop.example/robots.txt", o =>
{
    o.Timeout = TimeSpan.FromSeconds(10);  // a slower answer counts as dead
    o.Concurrency = 10;                    // checks at once
    o.Recheck = TimeSpan.FromMinutes(1);   // first wait before a dead proxy is checked again
    o.WaitForLive = TimeSpan.FromMinutes(5);  // with none alive; zero fails the run at once
});
```

Your own check needs no URL. An `IProxyChecker` is made for each run from DI, like the other parts of a site:
its constructor gets your services and, if it asks, the `SiteOptions` and a `SiteHttp`, which sends a request
the way the site's requests go; the timing options above still apply, and it is disposed when the run ends.
`HttpProxyChecker` can be a part of it:

```csharp
public sealed class NotBannedChecker(IBanList bans, SiteHttp http) : IProxyChecker
{
    private readonly HttpProxyChecker _http = new(new Uri("https://shop.example/robots.txt"), http);

    public async ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken ct)
        => !await bans.ContainsAsync(proxy.Address, ct) && await _http.IsAliveAsync(proxy, ct);
}

s.CheckProxies<NotBannedChecker>(o => o.Concurrency = 4);
```

Without checks a proxy that gave no response rests for `ProxyRest` (5 minutes), like a blocked one.

Limits belong to the server: they apply per host and are shared by every site of the process, and when two
sites hit the same host, the stricter settings win. Unless set, a host gets **1 request per second and 2 at a
time**; that is why 4 workers against one host still make about 1 rps — set `HostRate` for more.

By default 2xx is accepted, 5xx and network errors are retried with backoff, 429 pauses the host,
404 and 410 are rejected, any other status fails the request. A classifier can turn any response into
`Accept`, `Retry`, `Blocked`, `Reject` or `Fail`. Classifiers run as a chain, each one seeing the verdict
before it. **A site with no classifiers uses `DefaultResponseClassifier` alone; once you add your own, the chain
is only what you add**, so put `DefaultResponseClassifier` first to keep the default rules (an API that
answers 401 with data needs a rule of its own either way):

```csharp
using System.Text;
using Kumo.Abstractions.Http;

public sealed class CaptchaIsBlock : IResponseClassifier
{
    public ResponseVerdict Classify(FetchOutcome o)
        => o.Response is { } r && Encoding.UTF8.GetString(r.Body.Span).Contains("g-recaptcha")
            ? ResponseVerdict.Blocked("captcha")
            : o.Verdict;
}
```

A verdict can give up sooner than the site's `MaxAttempts`, and `o.Attempt` tells which attempt this is
(blocks do not count):

```csharp
ResponseVerdict.Retry("country restriction") with { MaxAttempts = 2 }
```

### Interceptors and HTTP handlers

To sign requests, add a token, answer from a cache or change a request by its `Meta`, wrap the attempts of
a site in an interceptor. It works over any fetcher, sees the request and the chosen proxy and user agent,
and may call the rest of the chain again or answer itself. Interceptors are made for each run from DI, the
first one outermost. The journal keeps the queued request, not the one changed here, so a token in a header
is not stored:

```csharp
public sealed class ApiToken(TokenCache tokens) : IFetchInterceptor
{
    public async Task<Response> FetchAsync(Request request, FetchContext context, FetchNext proceed, CancellationToken ct)
    {
        var response = await proceed(request.WithHeader("Authorization", await tokens.GetAsync(ct)), context, ct);
        if (response.StatusCode != 401)
            return response;

        tokens.Reset();
        return await proceed(request.WithHeader("Authorization", await tokens.GetAsync(ct)), context, ct);
    }
}

s.Intercept<ApiToken>();
```

Plain `DelegatingHandler`s, your own or from a package, go into the site's `HttpClient`, the first one
outermost. In `request.Options` they find the Kumo request (`KumoHttp.Request`, with its `Meta`), the proxy
(`KumoHttp.Proxy`) and the site (`KumoHttp.Site`). `IHttpClientFactory` keeps them across runs, so they
hold no run state:

```csharp
s.AddHttpHandler<HarRecorder>();                   // from DI
s.AddHttpHandler(sp => new MyHandler(...));        // made by you
```

To see what goes out, turn on `Debug` for `Kumo.Fetching.HttpFetcher`: each request is logged after all the
handlers, with its method, URL, HTTP version, proxy and headers (`Cookie` and `Authorization` masked), and its
answer with the time it took. `Accept-Encoding: gzip, deflate, br` is added below that by the decompression.
Each page in the journal keeps the proxy it came through, and a failed or rejected request's reason ends with
`(via http://host:port)`.

### Sinks

```csharp
items.SaveTo(new JsonLinesSink<Product>("products.jsonl"));
items.SaveTo(new CsvSink<Product>("products.csv"));
items.SaveTo<PostgresProductSink>(o => o.Batch(500));
```

File sinks write a run into `{path}.{run}.part` and replace the file only when the run finishes well.

Pages can go to a sink straight from the site, bodies and all, with nothing copied into a journal — for
images, PDFs, archives of raw HTML:

```csharp
site.SaveTo(new BodyFilesSink<ImagePage>("output/images", page => $"{page.Meta["sku"]}.jpg"));
site.SaveTo<ImagePage, MyImageSink>();      // your own ISink<ImagePage> gets the pages
```

`BodyFilesSink` writes each body into its own file, whole or not at all; a name may not lead out of the
directory.

Such a sink still reads the bodies from Kumo's store, so every image is kept twice: in the database and in
your files. With `Direct()` the fetcher hands each page straight to the sink and its body is never stored:

```csharp
site.SaveTo(new BodyFilesSink<ImagePage>("output/images", page => $"{page.Meta["sku"]}.jpg"),
    o => o.Direct().Parallelism(4));
```

- The journal keeps what was fetched without the body (URL, status, headers, request), so statistics still
  count the pages; these pages cannot be reprocessed.
- No other step may read them: a navigator, processor or plain sink on the same pages fails the build.
- Pages come as they are fetched, so `Waiting` does not apply. `Parallelism(n)` is how many writes go at once
  (1 by default; `SaveTo<TPage, TSink>` gets a sink per writer); `WithParents(n)` works.
- `Direct().Batch(20)` writes up to 20 pages at once and commits them in one transaction: the fetcher hands a
  page over and goes on, its request stays leased until the batch is in. A batch waits at most a poll interval
  for more; the buffer holds `Batch × Parallelism` pages, and when it is full the fetchers wait. A batched
  sink is the only direct sink of its pages. A failed batch is retried whole (fetched again) or, on a skip,
  written page by page, so one bad page alone is skipped.
- Still at-least-once: a request completes only after the write, so after a crash the page is fetched and
  written again. `ItemOrigin` is the site and the request id here, the same after a refetch.
- A failed write is decided like any sink's (by default retried, then the run stops); a retry fetches the
  page again, as its body is kept nowhere, and a skip fails the request.
Your own sink gets batches; `ItemSink<T>` is there for one item at a time:

```csharp
using Kumo.Abstractions.Processing;

public sealed class PostgresProductSink(NpgsqlDataSource db) : ISink<Product>
{
    public async ValueTask WriteAsync(IReadOnlyList<SinkItem<Product>> batch, CancellationToken ct) { /* upsert */ }

    // called once when the run finishes well; not after a failure
    public ValueTask CompleteAsync(SinkCompletion completion, CancellationToken ct) => default;
}
```

### Resume, reprocess, keep

```csharp
await runner.ResumeAsync<ShopPipeline>();                      // the latest run, where it stopped
await runner.RunOrResumeAsync<ShopPipeline>();                 // that, or a new run when it cannot go on
await runner.ReprocessAsync(runId);                            // a step you added catches up on stored pages
await runner.ReprocessAsync(runId, from: "products-v2");       // that step and everything after it, again
var stats = await runner.GetStatsAsync(runId);

p.KeepLastRuns(10).KeepFor(TimeSpan.FromDays(30));            // cleaned in the background
await runner.PinAsync(runId);                                  // never cleaned
```

A run remembers its pipeline. Before a resume or a reprocess starts anything, Kumo compares: a step added since
catches up on the journals, a removed one is left behind, but a step that now reads another journal, has another
role or writes another type cannot go on from its stored position. It also reads the next and the last entry of
each journal still to be read with your current types. If anything does not fit, `ResumeAsync` and
`ReprocessAsync` throw `IncompatibleRunException` with the reasons and touch nothing; `RunOrResumeAsync` and
`RunOnStart` log them, mark the old run incompatible and start a new one.

### Trial runs, reprocessing and requests of a run

Limits for one launch go on top of the sites' own and are not kept with the run, so a later resume crawls
everything:

```csharp
await runner.RunAsync<ShopPipeline>(new RunOptions().Limit<ArticlePage>(1000));
await runner.RunOrResumeAsync<ShopPipeline>(new ResumeOptions { MaxRequests = 500 });

builder.Services.AddKumo(k => k
    .AddPipeline<ShopPipeline>()
    .RunOnStart<ShopPipeline>(o => o.Limit<ArticlePage>(1000)));    // or o.Reprocess(from: "products")
```

`RunOnStart` takes configuration over what is set in code, from `Kumo:RunOnStart:{pipeline}`, so a trial run or a
reprocess needs no change of code. Page types go by class name:

```
dotnet run -- --Kumo:RunOnStart:shop:Limits:ArticlePage=1000
dotnet run -- --Kumo:RunOnStart:shop:ReprocessFrom=products        # or Reprocess=true; reprocesses the latest completed run
```

Keys: `ResumeUnfinished`, `ReleaseLeases`, `StopApplicationWhenDone`, `MaxRequests`, `Limits:{PageType}`,
`Reprocess`, `ReprocessFrom`.

The requests of a run, with the reason of the last failure, and what to do with them:

```csharp
var rejected = await runner.ListRequestsAsync(runId, RequestStatus.Rejected);            // every site; or one
await runner.RequeueAsync(runId, RequestStatus.Rejected, r => r.LastError!.Contains("country"));
await runner.ResumeAsync(runId);                                                        // fetches them again

// a completed run's sinks are done: take the requests into a new run, which starts from them alone
await runner.RunAsync<ShopPipeline>(new RunOptions().StartWith(rejected));
```

`RequeueAsync` is not for a completed run (a file sink would be replaced by what comes then alone), nor for one
going on in the process. A new run from `StartWith` has no parent pages of the old one: a processor that reads
`page.Parent` gets none for them.

To see what a site turned away, keep the answers with body and headers, up to a number of each page type:

```csharp
s.KeepRejected(r => r.StatusCode == 404, max: 200);    // rejected, failed and given up on

foreach (var kept in await runner.ListRejectedResponsesAsync(runId, "shop"))
    Console.WriteLine($"{kept.Response.Url} {kept.Reason} via {kept.Proxy}: {kept.Response.Headers.GetValueOrDefault("x-cache")}");
```

### Failures

A bad page does not stop a run: by default a processor skips the entry and records it in the run's
failures, a sink retries and then stops the run (it can be resumed), storage errors are retried.
Replace the policy with your own `IKumoExceptionHandler`:

```csharp
using Kumo.Abstractions.Failures;

builder.Services.AddSingleton<IKumoExceptionHandler, MyHandler>();
```

### Looking into the database

The `kumo` tool reads a SQLite database as it is stored, so it needs none of your types and never writes to it:

```bash
dotnet tool install -g KumoScraper.Cli --prerelease

kumo runs shop.db
kumo stats shop.db 7f3a                                # a run by the start of its id
kumo requests shop.db 7f3a --status rejected
kumo failures shop.db 7f3a
kumo items shop.db 7f3a --stage ProductProcessor       # a step's journal, as JSON
kumo pages shop.db 7f3a --export pages/                # bodies unpacked, one file each, and index.jsonl
```

Bodies are kept brotli-compressed, except those of formats that are compressed already (images, archives,
fonts, video) and those brotli does not make smaller.

## Testing

`KumoScraper.Testing` builds pages from saved responses, so pages, navigators and processors are tested
without network:

```csharp
using Kumo.Abstractions.Pages;
using Kumo.Tests.Base;

var page = Page.FromFile<ProductPage>("Fixtures/product.html", "https://shop.example/p/31");

Assert.Equal(416.99m, page.Price);

var products = await new ProductProcessor().ProcessAsync(page, ct).ToListAsync(ct);
```

`AddKumoSqliteInMemory()` and `SiteOptions.SetHttpHandler(...)` run a whole pipeline in a test against
saved pages; see `src/Kumo.Samples.Shop.Tests`.

## More

- [Design](docs/design.md): every rule and the reasons behind it.
- `src/Kumo.Samples.Shop`: a complete pipeline over a test shop, with tests on saved pages.

## License

MIT
