# Kumo — дизайн

Библиотека для целевого скрапинга на .NET 10.

**Суть:** загрузка и обработка разделены. Между ними лежат сохранённые сырые страницы
и журналы этапов в Postgres, поэтому любой run можно продолжить после падения
или обработать заново, не обращаясь к сайту.

```
            ┌───────────────────────────── Run (runId) ─────────────────────────────┐
            │                                                                        │
  Spider ──► очередь ──► лимитер ──► загрузка ──► raw store + журнал страниц         │
  (навигация)   ▲                                        │                           │
            │   └──── Follow(...) ◄──────────────────────┤                           │
            │                                            ▼                           │
            │                         Processor<TPage, TOut> ──► журнал TOut         │
            │                                                         │              │
            │                         Processor / Crawl / Sink ◄──────┘ (по позиции) │
            └────────────────────────────────────────────────────────────────────────┘
```

## Роли

| Компонент | Что делает | Чего не делает |
|---|---|---|
| **Spider** | Навигация: стартовые запросы, разбор ссылок, `Follow`, тип страницы | Не извлекает данные |
| **Page** | Тип страницы как класс C#: `Url`, `Response`, `Html`, `Json`, `Parent` | — |
| **Processor** | `IProcessor<TIn, TOut>`: страница или record → records | Не знает, куда пишутся данные |
| **Sink** | `ISink<T>`: запись в БД, файл, API | — |
| **Limiter / Proxy / UA** | Точки расширения загрузки, общие по типу (singleton) | — |

## Правила

- **Спайдер разбирает страницу только ради ссылок.** Данные извлекают только процессоры.
- **Данные из навигации** берутся через `page.Parent`: процессор смотрит в страницу, с которой пришёл спайдер.
- **Режим этапа:** по умолчанию ждёт завершения предыдущего этапа; `Streaming()` берёт данные по мере появления.
  Одинаково для `Process`, `Crawl` и `SaveTo`. У первого `Crawl` входа нет, и опции `Streaming` у него нет.
- **Потребители независимы:** у каждого процессора и sink'а своя позиция в журнале.
- **Имена стабильные:** по умолчанию из типа; `Named(...)` обязателен, если тип повторяется
  (проверяется при сборке пайплайна). Перепарсинг — это новое имя, то есть позиция с нуля.
- **Атомарность:** выход и позиция коммитятся одной транзакцией на каждый элемент.
  Внешние sinks получают «как минимум один раз», поэтому должны делать upsert.
- **Параллельность:** `Parallelism(n)` — n потоков по `seq % n`, у каждого своя позиция.
  Этап завершён, когда все потоки дошли до конца журнала. n фиксируется при старте run;
  `Resume` использует сохранённое n, новое значение действует со следующего run.
- **Лимиты:** лимитер — singleton по типу, общий для всех этапов, которые его указали.
  Получает обратную связь через `OnResponse` (429, `Retry-After`). `MaxRps` этапа — дополнительное ограничение.
  По умолчанию используется лимитер по домену на `PartitionedRateLimiter`.
- **Загрузка:** ретраи с backoff на таймауты, 5xx и 429. `IsBlocked(res)` ловит капчу, которая приходит как 200.
- **Records в журнале:** поля только добавляются и только nullable. Если тип не читается, run падает с понятной ошибкой.
- **Типы:** связность этапов с данными проверяет компилятор; для страниц после `Crawl` — проверка при сборке пайплайна.
- **Хранение:** `KeepLastRuns`, `KeepFor`, `Pin`.
- **Логи** через `ILogger`, в конце run — статистика.

## Хранение

```
Postgres:
  runs            (run_id, pipeline, status, started_at, pinned)
  stages          (run_id, stage, status, parallelism)
  requests        (run_id, stage, fingerprint, status, attempts, ...)   -- очередь Crawl
  stage_items     (run_id, stage, seq, type, payload jsonb, parent_id)  -- журналы
  stage_offsets   (run_id, consumer, partition, last_seq)               -- позиции

Raw store (файлы / S3):
  тела ответов со сжатием; ссылка на них хранится в stage_items
```

`LISTEN/NOTIFY` (или Channel внутри процесса) служит только сигналом «появились данные».
Сами данные всегда читаются из БД.

## Целевой API

### Типы страниц и данные

```csharp
public sealed class CatalogItemPage : Page;
public sealed class ProductPage : Page;

public record ProductLink(string Url);
public record Article(string Sku, string Brand, decimal Price, string? Category);
public record PriceChange(string Sku, decimal Old, decimal New);
```

### Спайдеры

```csharp
public class CatalogSpider : Spider
{
    public override IEnumerable<Request> Start() =>
        [Get("https://site.com/catalog", ParseCatalog)];

    async IAsyncEnumerable<Follow> ParseCatalog(Response res)
    {
        foreach (var href in res.Html.Links(".product a"))
            yield Follow<CatalogItemPage>(href);          // лист: скачать и сохранить
        if (res.Html.Link(".next") is { } next)
            yield Follow(next, ParseCatalog);              // навигация дальше
    }

    public override bool IsBlocked(Response res) => res.Html.Exists("#captcha");
}

// спайдер, который получает данные от предыдущего этапа
public class ProductSpider : Spider<ProductLink>
{
    public override IEnumerable<Request> Start(ProductLink link) =>
        [Get<ProductPage>(link.Url)];
}
```

### Процессоры

```csharp
public class LinksExtractor : IProcessor<CatalogItemPage, ProductLink>
{
    public async IAsyncEnumerable<ProductLink> ProcessAsync(CatalogItemPage page, CancellationToken ct)
    {
        yield return new ProductLink(page.Url.ToString());
    }
}

public class ArticleCardParser : IProcessor<ProductPage, Article>
{
    public async IAsyncEnumerable<Article> ProcessAsync(ProductPage page, CancellationToken ct)
    {
        yield return new Article(
            Sku:      page.Html.Text(".sku"),
            Brand:    page.Html.Text(".brand"),
            Price:    page.Html.Decimal(".price"),
            Category: page.Parent?.Html.Text("h1"));
    }
}
```

### Sinks и точки расширения

```csharp
public class PostgresArticleSink(NpgsqlDataSource db) : ISink<Article>
{
    public async Task WriteAsync(Article item, CancellationToken ct) { /* upsert по Sku */ }
}

public class SiteComLimiter : IRequestLimiter
{
    public ValueTask<IDisposable> AcquireAsync(Request request, CancellationToken ct) { ... }
    public void OnResponse(Request request, Response response) { /* 429 → притормозить */ }
}

public class MyProxies : IProxyProvider { ... }
public class MyAgents  : IUserAgentProvider { ... }
```

### Конфигурация и пайплайн

```csharp
services.AddKumo(k => k
    .UsePostgres(connectionString)
    .UseRawStore("/data/raw")
    .Retention(r => r.KeepLastRuns(10).KeepFor(TimeSpan.FromDays(30)))

    .AddPipeline("autoparts", p =>
    {
        var catalog = p.Crawl<CatalogSpider>(o => o
            .UseLimiter<SiteComLimiter>()
            .UseProxyProvider<MyProxies>()
            .UseUserAgentProvider<MyAgents>());

        var links = catalog.Process<LinksExtractor, ProductLink>();          // ждёт весь каталог

        var cards = links.Crawl<ProductSpider>(o => o
            .UseLimiter<SiteComLimiter>()                                    // общий лимит с каталогом
            .MaxRps(1)
            .Streaming());

        var articles = cards.Process<ArticleCardParser, Article>(o => o
            .Streaming()
            .Parallelism(4));

        articles.SaveTo<PostgresArticleSink>();
        articles.SaveTo<CsvSink<Article>>(o => o.Named("csv-export"));
        articles.Process<PriceChangeDetector, PriceChange>()
                .SaveTo<TelegramNotifier>();
    }));
```

### Запуск

```csharp
var runner = app.Services.GetRequiredService<IKumoRunner>();

var runId = await runner.StartAsync("autoparts");                  // новый run
await runner.ResumeAsync(runId);                                   // продолжить после падения
await runner.ReprocessAsync(runId, from: "parser-v2");             // только обработка по raw
await runner.PinAsync(runId);                                      // не удалять по политике хранения
```

### Тест процессора без сети и БД

```csharp
var page = Page.FromFile<ProductPage>("fixtures/product.html", url: "https://site.com/p/1");
var items = await new ArticleCardParser().ProcessAsync(page, default).ToListAsync();
Assert.Equal("0986452041", items[0].Sku);
```

## На будущее

Дизайн всё это допускает; ядро ради этого менять не придётся.

- Мульти-нодовость: Redis-лимитер, `FOR UPDATE SKIP LOCKED`, `LISTEN/NOTIFY`.
- JS-рендеринг: `IFetcher` на Playwright.
- robots.txt, повторный обход по расписанию.
- Разбивка потоков по ключу (`hash(key) % n`).
- Смена `Parallelism` внутри run: старые потоки добегают до общей точки, затем новое n.
- SQLite как второе хранилище.
- **Декларативные правила навигации.** `RuleSpider` описывает навигацию правилами
  (селекторы или шаблоны URL) и сам генерирует обработчик с обычными `Follow`,
  поэтому движок о правилах не знает. Подходит для типовых сайтов «каталог → пагинация → карточки»;
  позже правила можно хранить в конфиге. Сложные случаи (JSON API, формы, ветвление) — обычный спайдер.

  ```csharp
  public class CatalogSpider : RuleSpider
  {
      protected override void Rules(SpiderRules s) => s
          .Start("https://site.com/catalog")
          .Navigate(".next")                        // или по URL: .Navigate("/catalog?page=*")
          .Collect<CatalogItemPage>(".product a");  // или по URL: .Collect<ProductPage>("/product/*")
  }
  ```
