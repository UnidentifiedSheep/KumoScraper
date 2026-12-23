# Kumo — дизайн

Библиотека для целевого скрапинга на .NET 10.

**Суть:** загрузка и обработка разделены. Между ними лежат сохранённые сырые страницы
и журналы этапов в Postgres, поэтому любой run можно продолжить после падения
или обработать заново, не обращаясь к сайту.

**Каждый занят своим:** очереди хранят, что качать (по очереди на тип страницы),
загрузчик качает, процессоры разбирают страницы и решают, что дальше: отдают данные
или новые запросы.

```
            ┌──────────────────────────── Run (runId) ────────────────────────────┐
            │                                                                      │
            │  Site                                                                │
            │  Queue<CatalogPage> ─┐                                               │
            │  Queue<ProductPage> ─┼─► лимитер ─► загрузка ─► raw + журнал страниц │
            │          ▲           ┘                               │               │
            │          │ Request.Get<T>(url)                       ▼               │
            │          └──────────── Navigate<TProcessor> ◄── страницы TPage       │
            │                                                      │               │
            │                        Process<TProcessor, TOut> ◄───┘               │
            │                                  │                                   │
            │                        Process / Select / SaveTo (по позиции)        │
            └──────────────────────────────────────────────────────────────────────┘
```

## Пакеты

```
Kumo.Abstractions   — контракты без внешних зависимостей: Request, Response, Page, Page<TDocument>,
                      IPageParser<T>, IProcessor, ISink, интерфейсы хранилища и загрузки
Kumo                — движок, пайплайн, runner, загрузчик, лимитеры,
                      форматы страниц: HtmlPage (AngleSharp), JsonPage<T>/JsonPage (System.Text.Json)
Kumo.Tests.Base     — хелперы для тестов страниц, навигаторов и процессоров без сети (Page.FromFile и т.п.)
Kumo.Storage.EntityFramework — общая реализация хранилища на EF Core: KumoDbContext, EfKumoStore, EfRawStore
Kumo.Storage.Sqlite   — провайдер SQLite: в памяти (тесты, разовые запуски) или в файле (одна нода без Postgres)
Kumo.Storage.Postgres — провайдер Postgres
```

На nuget.org имя `Kumo` занято, поэтому пакеты называются `KumoScraper.*` (сборки и пространства имён — `Kumo.*`):
`KumoScraper`, `KumoScraper.Abstractions`, `KumoScraper.Storage.EntityFramework`, `KumoScraper.Storage.Sqlite`,
`KumoScraper.Testing` (это `Kumo.Tests.Base`). Postgres не публикуется, пока провайдера нет.

**Релиз:** тег `v1.2.3` или `v1.2.3-alpha.1` → `.github/workflows/release.yml`: сборка, тесты, пакеты с версией
из тега, публикация на nuget.org через Trusted Publishing (OIDC, имя пользователя nuget.org — секрет
`NUGET_USER`, ключа в секретах нет), GitHub Release с пакетами (с дефисом в версии — pre-release).
Без тега версия `0.0.0-dev`. `ci.yml` на каждый push и PR собирает, тестирует и проверяет упаковку.

Методы подключения (`AddKumo`, `AddKumoSqlite*`, `MigrateKumoAsync`, `AddKumoFetching`) — в пространстве имён
`Microsoft.Extensions.DependencyInjection`, как принято у библиотек .NET: находятся без лишнего using.
Это единственное исключение из правила «пространство имён = проект».

Хранилища зависят только от абстракций. Весь код, тесты и сэмплы лежат в `src/`;
хранилища и их тесты — в `src/Storages/` (в решении — папка `Storages`).

## Роли

| Компонент | Что делает | Чего не делает |
|---|---|---|
| **Site** | Очереди по типам страниц, загрузка, настройки загрузки, стартовые запросы | Не разбирает страницы |
| **Request** | URL + тип страницы (+ метод, заголовки, тело, приоритет). Попадает в очередь своего типа | — |
| **Page** | Тип страницы как класс C#: `Url`, `Response`, `Body`, `Parent`; `Page<TDocument>` добавляет `Document`. Свойства-чтения (Page Object) | Не собирает записи |
| **IPageParser\<T>** | Разбор тела ответа в документ формата `T` (HTML, JSON, XML, …) | — |
| **Processor** | `IProcessor<TIn, TOut>`: страница или record → records. С выходом `Request` — это навигация | Не знает, куда пишется выход |
| **Sink** | `ISink<T>`: запись в БД, файл, API | — |
| **Limiter / Proxy / UA** | Точки расширения загрузки, общие по типу (singleton) | — |
| **Fetcher** | Одна попытка загрузки; по умолчанию `HttpFetcher`, заменяется на сайт (`SetFetcher<T>`) | Не повторяет |
| **Классификаторы** | Цепочка, которая решает, что значит ответ: Accept / Retry / Blocked / Reject / Fail | Не разбирают DOM |

## Правила

### Страницы
- **Страница читает (Page Object).** Селекторы сайта живут в свойствах страницы
  (`page.Price`, `page.NextPage`) — то, что написано на странице, как есть.
- **Страница не превращается в запись сама.** Сборка записи — логика обработки, она живёт в процессоре.
  Иначе один raw нельзя было бы обработать по-разному (процессор v1 и v2 разных run'ов).
- **Формат определяется типом страницы.** `Page<TDocument>` разбирает тело своим `Parser`
  лениво и один раз. Готовые форматы в `Kumo`: `HtmlPage`, `JsonPage<T>`, `JsonPage`.
  Свой формат — это `IPageParser<T>` плюс базовая `Page<T>`. Конкретная страница может переопределить
  `Parser`, чтобы обойти особенности сайта.
- **Данные из навигации** берутся через `page.Parent` / `page.ParentAs<T>()`: родитель — страница,
  из которой навигатор сделал запрос на эту.
- Код группируется по сайту: `Pages/`, навигаторы и процессоры рядом.

### Навигация
- **Навигатор — обычный процессор с выходом `Request`**: `IProcessor<ListingPage, Request>`.
  Отдельного интерфейса нет. Регистрируется через `site.Navigate<TProcessor>()`.
- **Маршрутизация по типу страницы.** `Request.Get<ProductPage>(url)` попадает в `Queue<ProductPage>`
  того сайта, на котором зарегистрирован навигатор. Связывать навигаторы в пайплайне не нужно.
- **Навигаторы всегда streaming** (иначе очереди ждали бы процессоры, а процессоры — очереди)
  и работают только при обходе: при перепарсинге они не запускаются.
- **Атомарность:** запросы навигатора попадают в очередь в одной транзакции со сдвигом его позиции.
- **Дедупликация** по отпечатку запроса (метод + нормализованный URL + тело) в пределах сайта и run.
- **Свои данные в запросе:** `Request.With("sku", "007")` → `page.Meta["sku"]` (аналог `meta` в Scrapy). Строки,
  хранятся вместе с запросом в очереди и в журнале страниц; в отпечаток не входят — тот же URL с другими
  данными считается тем же запросом, остаётся первый.
- **Пробный прогон:** `s.MaxRequests = N` — сайт принимает в run не больше N запросов (стартовые, навигаторы,
  `StartFrom`), лишние отбрасываются с одной строкой в лог. Считается в порядке постановки, то есть вширь.
  Срез сверху вниз — `s.MaxRequestsOf<SearchPage>(2)`: две страницы листинга и всё под ними. Лимит по типу
  считает отпечатки: дубликат или повтор пачки после сбоя второго места не занимает. При продолжении run'а
  отпечатки восстанавливаются из очереди. Оба лимита примерные: параллельные навигаторы считают одновременно.
  Глубина и приоритет для среза не годятся: страницы листинга 2…N на той же глубине, что и карточки первой.
- **Сайт завершён**, когда все его очереди пусты, ничего не качается, все навигаторы дочитали журнал
  и (для `StartFrom`) источник завершён.
- **Вход от другого этапа:** `p.Site("cards").StartFrom(links, l => Request.Get<ProductPage>(l.Url))` — шаг
  пайплайна (на `SiteBuilder`, не в `SiteOptions`): элемент → запрос(ы) в очередь сайта в одной транзакции
  со сдвигом позиции. Имя по умолчанию `cards<-links`, режим как у всех шагов. URL только абсолютный
  (у элемента нет страницы), родителя у таких запросов нет. Сайт завершён, когда завершены и все его
  `StartFrom`. Цикл этапов (сайт кормит сам себя через шаги) — ошибка сборки: для этого есть навигатор.

### Обработка
- **Опции шага:** `Process<T, TOut>(o => o.Named("v2").WithParents(2))`, так же у `Navigate` и `SaveTo`.
- **Процессор — класс или лямбда в пайплайне.** Для простой логики:
  `site.Select("products", (ProductPage p) => new Product(p.Title, p.Price))`, также `SelectMany` (1 → N)
  и `Where` (фильтр). Имя обязательно: у лямбды нет типа, из которого взять стабильное имя потребителя.
  Класс нужен, когда есть зависимости из DI, логика большая или используется в нескольких пайплайнах.
- **Процессор после сайта** получает страницы своего типа `TIn` из журнала страниц сайта.
- **Контекст входа:** наследник `ContextProcessor<TIn, TOut>` (процессор или навигатор) получает
  `ProcessContext`: происхождение входной записи (`ItemOrigin`), пайплайн, шаг и номер попытки. `Key` один на
  «эту запись в этом шаге»: тот же при повторе и после падения, а у шага над страницами — и при перепарсинге
  (seq страницы фиксируется при загрузке). Для идемпотентных вызовов других сервисов из процессора.
  Обычный `IProcessor` не меняется; лямбды контекст не получают.
- **Режим:** по умолчанию этап ждёт завершения предыдущего; `Streaming()` берёт данные по мере появления.
  Одинаково для `Process`, `Select`, `SaveTo`, `StartFrom` — без исключений, sink тоже ждёт. `p.Streaming()`
  делает потоковый режим умолчанием пайплайна; `Waiting()` возвращает шагу ожидание.
- **Завершение этапов:** сайт — очередь пуста и навигаторы дочитали (двойная проверка); шаг — источник
  завершён и шаг его дочитал (одной проверки хватает: завершённый источник не растёт); run — завершены все.
  Runner проходит этапы от источников к потребителям, пока проход что-то меняет, поэтому цепочка
  завершается за один опрос. Статусы в памяти; при продолжении run'а вычисляются заново по базе.
- **Потребители независимы:** у каждого процессора и sink'а своя позиция в журнале.
- **Имена стабильные:** имя шага хранится в базе (позиции, журнал выхода), поэтому оно не должно меняться
  от переименования класса. Порядок: `Named(...)` в пайплайне → `[KumoStep("name")]` на классе процессора,
  навигатора или sink'а → имя типа (generic читаемо: `JsonLinesSink<Product>`). Повтор имени — ошибка при
  сборке пайплайна. Перепарсинг — это новое имя, то есть позиция с нуля.
- **Что runner создал, то он и освобождает:** процессоры, навигаторы, sink'и из `SaveTo<T>()`, fetcher,
  классификаторы и стратегия сайта — в конце run'а. Экземпляры, переданные пользователем (`SaveTo(sink)`),
  и общие сервисы из DI (лимитер) не трогаются.
- **DI-scope на поток:** каждый поток шага и каждый загрузчик сайта создаются в своём scope, scope
  освобождается вместе с ними. Scoped-зависимости (`DbContext`) не делятся между потоками и run'ами.
- **Атомарность:** выход и позиция коммитятся одной транзакцией на каждый элемент.
  Внешние sinks получают «как минимум один раз», поэтому должны делать upsert. Записанная sink'ом
  пачка коммитится без отмены: штатная остановка не даёт дублей, дубль возможен только при падении.
- **Параллельность:** `Parallelism(n)` (1–64, у любого шага) — n потоков по `seq % n`, у каждого своя позиция.
  Шаг дочитал, когда дочитали все потоки. n фиксируется при первом запуске шага в run: runner создаёт
  строки позиций всех n разделов, при продолжении их число и есть n (новое значение — со следующего run).
  Всё, что создаёт runner (процессоры, навигаторы, sink'и из `SaveTo<T>()`), — по экземпляру на поток;
  экземпляр из `SaveTo(sink)` общий и должен быть потокобезопасным. Выход пишется в порядке завершения:
  порядок держится только внутри потока. На SQLite запись идёт в один поток, поэтому выигрыш там, где
  время уходит не на базу: 200 страниц с задержкой 20 мс — 5.4 с при n = 1 и 1.4 с при n = 4,
  с лёгким процессором разницы нет.

### Загрузка
- **Цикл сайта** (`SiteFetcher`) — пул из `Workers` загрузчиков (`WorkerPool<T>`): каждый берёт
  следующий запрос, как только освободился, поэтому медленный запрос держит только свой слот; поставщик
  выдаёт из очереди столько, сколько свободных загрузчиков, и ждёт освобождения или `PollInterval`
  (отложенные повторы). Ошибка одного запроса не останавливает пул — что с ней делать, решает
  `IKumoExceptionHandler`. `WorkerPool<T>` не знает про запросы — его же используют потребители журналов.
- **Одна попытка** (`FetchAttempt`): лимитер → загрузка → цепочка классификаторов → отчёт лимитеру →
  обработчик вердикта (`VerdictDispatcher`): тело в raw store и страница в журнал `<site>:<PageType>`
  (вместе с `Complete` в одной транзакции) — или обратно в очередь.
  Тело пишется до транзакции: тело без записи удалится вместе с run'ом, запись без тела была бы битой.
  Если ожидание лимитера съело почти всю аренду, запрос не качается — его получит следующая выдача.
- **`IFetcher` делает одну попытку**; по умолчанию `HttpFetcher`, свой — `site.SetFetcher<TFetcher>()`
  (один на сайт). `HttpFetcher` на `HttpClient`: заголовки сайта плюс заголовки запроса
  (запрос важнее), метод и тело, редиректы (в `Response.Url` — итоговый адрес), распаковка, таймаут,
  предел размера тела. Сетевые ошибки и таймауты — исключения, любой HTTP-статус — ответ.
- **Повторы — через очередь**, а не в памяти: `Retry(at)` в хранилище, поэтому они переживают перезапуск
  и не держат слот загрузки.
- **Когда повторять и когда сдаваться** решает стратегия сайта (`IRetryStrategy`, `site.SetRetryStrategy<T>()`):
  время следующей попытки или `null` — сдаться (`Failed` с причиной). По умолчанию
  `ExponentialRetryStrategy`: backoff 2 с · 2ⁿ⁻¹ до 10 мин с джиттером ±20%, `Retry-After` важнее,
  сдаётся после `MaxAttempts` (5) для `Retry` и `MaxBlocked` (50) для `Blocked`; наследуется
  (виртуальные `AfterRetry`, `AfterBlock`, `Jitter`).
- **Что делать с запросом после вердикта** — по обработчику на вердикт (`Accept` — тело в raw, затем
  страница в журнал и `Complete`; `Reject`; `Fail`; `Retry` и `Blocked` — через стратегию сайта, которая
  приходит вместе с попыткой). Обработчики — singleton'ы в DI (`services.AddKumoFetching()`), от сайта
  не зависят; диспетчер при создании проверяет, что на каждый вердикт ровно один обработчик. Обработчики
  внутренние: запись страницы в журнал не должна ломаться настройками, всё настраиваемое — в стратегии
  и классификаторах.
- **`Blocked` не тратит попытки** (это проблема скорости, а не запроса): хранилище считает блокировки
  отдельно (`Blocks`), запрос возвращается в очередь через `Retry-After` или backoff.
- **Цепочка классификаторов** решает, что значит ответ. Если сайт ничего не задал — работает только
  стандартный `DefaultResponseClassifier` (таблица ниже). Своя цепочка **заменяет** стандартный:
  `site.UseClassifier<DefaultResponseClassifier>().UseClassifier<ForbiddenIsRateLimit>()` — стандартный
  явно первым, если нужна его таблица; без него ответ с любым статусом начинает с `Accept`, а сетевая
  ошибка или таймаут — с `Retry`, так что повторы работают и без стандартного классификатора. Если цепочка
  всё же вернула `Accept` без ответа, это `Fail` с причиной: сохранить нечего, а иначе запрос возвращался бы вечно.
  Каждый классификатор получает `FetchOutcome` (запрос, ответ или ошибка, вердикт до него) и возвращает
  тот же вердикт или свой; классификаторы переиспользуются между сайтами. Своя таблица — наследник
  `DefaultResponseClassifier` (виртуальные `OnSuccess`, `OnStatus`, `OnException`) в начале цепочки.
  Классификаторы работают с `Response`, а не с разобранной страницей, чтобы не разбирать её дважды.
  Упавший классификатор — запрос `Failed` с его ошибкой.
- **Стандартная таблица:**

  | Что пришло | Вердикт |
  |---|---|
  | 2xx | `Accept` |
  | сетевая ошибка, таймаут, 5xx, 408 | `Retry` (с `Retry-After`, если есть) |
  | 429 | `Blocked` (+ `Retry-After`): повтор и пауза хоста |
  | 404, 410 | `Reject`: навсегда, без повторов, страница не сохраняется |
  | прочие 4xx и 3xx, тело больше предела | `Fail`: навсегда, запрос `Failed` |

- **Вердикты:** `Retry(reason, after)` — временно (техработы, обрезанный HTML); `Blocked(reason)` — повтор
  и пауза хоста (капча, 403 как ограничение скорости); `Reject(reason)` — soft 404; `Fail(reason)` —
  постоянная ошибка.
- **`Set` — замена, `Use` — цепочка.** У сайта один fetcher, один лимитер, одна стратегия повторов,
  один прокси-провайдер и один провайдер User-Agent (`SetFetcher`, `SetLimiter`, `SetRetryStrategy`,
  `SetProxyProvider`, `SetUserAgentProvider`); классификаторов — цепочка (`UseClassifier`).
- **Прокси и User-Agent:** `s.SetProxies("proxies.json")` / `s.SetUserAgents("agents.json")` — ротация по умолчанию
  из JSON (прокси — массив объектов `{ "address", "user", "password" }`, адрес http/https/socks4/socks4a/socks5;
  агенты — массив строк). Список читается при старте run'а (ошибка в файле — run `Failed` сразу), каждый run
  перечитывает файл. Свой провайдер — `SetProxyProvider<T>()` / `SetUserAgentProvider<T>()` (`IProxyProvider`,
  `IUserAgentProvider`; `InitializeAsync` при старте run'а). Свой источник списка для провайдера по умолчанию —
  `IProxyLoader<RotatingProxyProvider>` / `IUserAgentLoader<RotatingUserAgentProvider>` в DI. Основа — `Rotation<T>`:
  по кругу, элемент можно отстранить на время; если отстранены все, выдаётся тот, кто вернётся раньше.
  Прокси, который получил `Blocked` или не дал ответа вовсе, отстраняется на `ProxyRest` (5 мин):
  `IProxyProvider.Report(proxy, outcome)` получает итог каждой попытки.
- **Проверка прокси:** `s.CheckProxies(url, o => ...)` — URL обязателен, своего по умолчанию нет (чужой сервис не
  подставляем). `HttpProxyChecker`: GET через прокси на свежем соединении, жив при любом ответе, кроме 407 и 5xx
  (их отдаёт сам прокси, когда не достучался); исключение или `Timeout` (10 с) — мёртв. URL — часть
  `HttpProxyChecker` (`new HttpProxyChecker(url)`), не общих настроек: в `ProxyCheckOptions` только то, как идут
  проверки (`Timeout`, `Concurrency`, `Recheck`), для любого чекера. Свой — `CheckProxies<T>()`, без URL; создаётся
  на run из DI, как остальные компоненты сайта, освобождается с run'ом; `HttpProxyChecker` можно взять внутрь.
  `CheckProxies<HttpProxyChecker>()` — ошибка сразу: ему нужен URL. Провайдер получает чекер в конструкторе
  (`RotatingProxyProvider` принимает, свой провайдер без такого параметра — ошибка сборки, как и проверка без прокси). Проверки идут мимо лимитов хоста,
  не больше `Concurrency` (10) одновременно.
  - **Старт:** проверяются все; run начинается с первым живым, остальные входят по мере прохождения.
  - **Нет ответа** (не `Blocked`) — прокси сразу выходит из ротации и проверяется заново, прошёл — вернулся.
    `Blocked` по-прежнему означает отдых: прокси жив, его забанили.
  - **Мёртвые** перепроверяются в фоне: `Recheck` (1 мин), удваивается до 30 мин.
  - **Живых нет:** запрос ждёт, только пока идёт проверка, которая может вернуть прокси (стартовая или после
    сбоя); перепроверку мёртвых не ждёт. Иначе `NoLiveProxyException`, по умолчанию Stop — run `Failed` сразу,
    на старте или в середине.
  - Состояние живёт в провайдере одного run'а: новый run проверяет всё заново. В лог: «N из M живы» после
    стартовых проверок, переходы отдельных прокси — Debug. Выбор попадает в fetcher явно
  (`FetchContext`); `HttpFetcher` ставит прокси своему обработчику на эту попытку и User-Agent, если его нет
  в заголовках запроса или сайта. Пауза хоста на `Blocked` у лимитера пока общая для всех прокси.
  Компоненты сайта создаются из DI; если конструктор принимает `SiteOptions`, получает настройки
  своего сайта.
- **Лимитер** (`IRequestLimiter`, `site.SetLimiter<T>()`) — компонент сайта, создаётся на run, как остальные;
  получает выбранный прокси (`FetchContext`) и итог попытки (`Report`). Общее между сайтами состояние свой
  лимитер держит в собственном синглтоне. По умолчанию `DomainRateLimiter`:
  - **вежливость — к серверу, а не к сайту:** лимиты действуют на хост и общие для всех сайтов и run'ов
    процесса (`HostThrottles`); задаются на сайте (`s.HostRate`, `s.HostConcurrency`), а если хост делят
    сайты с разными настройками — побеждает самая строгая (лимиты хоста только ужесточаются). Не задано —
    `DomainRateLimiterOptions` (1 запрос в секунду, 2 одновременно);
  - **`Rate`:** `Rate.PerSecond(2)`, `Rate.PerMinute(30)`, `Rate.Every(...)` — интервал между стартами с разбросом
    (jitter, по умолчанию ±10 %, `WithJitter(0)` — ровно): ровный темп выдаёт бота;
  - **прокси:** `s.ProxyRate` — темп на пару «хост + прокси» (IP банят раньше, чем ложится сервер), поэтому прокси
    выбирается до лимитера. `Blocked` через прокси ставит на паузу только эту пару, без прокси — весь хост
    (по `Retry-After` или 30 с, удваивается при блокировках подряд до 10 мин, сбрасывается на `Accept`);
  - **RPS считается по попыткам**, с повторами; редиректы внутри `HttpClient` идут мимо лимитера;
  - **медленный темп:** загрузчиков у сайта не больше, чем запросов успеет начаться за время аренды — иначе
    аренды истекали бы в ожидании лимитера.
- **Куки:** у каждого сайта свой `CookieContainer` (переживает пересоздание HTTP-обработчиков),
  отключаются настройкой сайта. Каждый run начинается с чистой сессии: cookies прошлого run'а сбрасываются
  на старте. Два одновременных run'а одного пайплайна в одном процессе делят cookies.
- **Настройки сайта** общие для всех очередей; *план:* **настройки очереди** (`Queue<TPage>(...)`) их уточняют —
  приоритет, `MaxRps`, свой прокси.
- **Страницы из журнала** (`PageLoader`): запись журнала (`PageRecord` — ответ без тела + ключ тела + запрос)
  → тело из raw store → `Page.Create`. Родители загружаются на глубину, которую объявил процессор:
  `WithParents(n)`. По умолчанию у процессоров 1 (родитель без своего родителя), у навигаторов 0 —
  им родитель почти не нужен, а это лишнее чтение тела на каждую страницу. Шагам, которые читают данные,
  а не страницы, `WithParents` задать нельзя (ошибка при сборке). Разбор документа по-прежнему ленивый.
- **Упавшие запросы с причинами** читаются из хранилища (`ListRequestsAsync(run, site, status)`).

### Прочее
- **Records в журнале:** поля только добавляются и только nullable. Если запись не читается (несовместимый
  record, неизвестное имя типа), бросается `JournalFormatException`, и обработчик по умолчанию сразу
  останавливает run (`Failed`), не пропуская записи: иначе пропустились бы все записи этого типа.
  Позиция стоит на месте — после исправления кода run продолжается с неё.
- **Типы:** связность этапов с данными проверяет компилятор; типы страниц у навигаторов и процессоров
  после сайта — при сборке пайплайна.
- **Хранение:** `p.KeepLastRuns(10).KeepFor(TimeSpan.FromDays(30))` на пайплайне. Run хранится, пока
  выполнено хотя бы одно заданное правило (после простоя последние N не пропадут); без правил хранится всё.
  Никогда не удаляются закреплённые (`PinAsync`/`UnpinAsync`), `Running`, идущие в этом процессе и самый
  последний run пайплайна. Возраст считается от окончания run'а. После run'а ничего не удаляется само:
  `CleanupAsync(pipeline)` по запросу, а если у пайплайна задано хранение — фоновый `KumoRetentionService`
  раз в `KumoOptions.RetentionInterval` (сутки). Время последней проверки хранится в базе
  (`RetentionChecks`), поэтому перезапуски не чистят чаще.
- **Прогресс:** раз в `KumoOptions.ProgressInterval` (минута; ноль — выключено) идущий run пишет строку в лог:
  очереди по сайтам, RPS за интервал с одной цифрой после запятой, выход процессоров, записанное sink'ами
  (прочитано минус пропущено; у `StepStats` есть `Read`), сбои.
- **Статистика:** `GetStatsAsync(runId)` — длительность, счётчики очередей по сайтам, выход процессоров
  и пропуски по шагам, число сбоев. В конце run'а — сводка одной строкой в лог (Information).
- **Обработчик исключений** `IKumoExceptionHandler` (заменяемый через DI; `DefaultKumoExceptionHandler`
  публичный, свой может отдать ему остальное). Получает `KumoFailure` (вид: запись, запрос, чтение; роль
  этапа; номер неудачи подряд) и решает: `Skip`, `Retry(delay)` или `Stop`. Умолчания:
  - запись процессора, навигатора, `StartFrom` — `Skip` (сломанная страница, повтор не поможет);
  - запись sink'а — `Retry` 1, 2, 4, 8, 16 с, потом `Stop`: терять данные молча хуже, чем остановить run,
    который можно продолжить;
  - ошибка попытки загрузки вне HTTP (база, обработчик вердикта) — `Retry` через очередь с удвоением от 30 с
    до 10 мин, 4 раза, потом `Skip` (запрос `Failed`). Такие ошибки считаются отдельно (`Errors`) и не
    расходуют HTTP-попытки (`Attempts`): моргнувшая база — не вина сайта;
  - чтение журнала или очереди — `Retry` с удвоением до 1 мин, 10 раз, потом `Stop`.
  Обработчик бросил исключение — `Stop`. `Stop` → run `Failed` с исходным исключением. Пауза `Retry`
  ограничена 49 днями (предел таймера); остановка run'а никогда не бросает, run всегда получает статус.
- **Журнал сбоев** (`Failures`): пропущенная запись — в одной транзакции со сдвигом позиции, проваленный
  запрос — с его `Fail`, остановка run'а — отдельной записью. У записи есть решение (`Skip` / `Stop`),
  поэтому пропуски в статистике не смешиваются с остановками. `ListFailuresAsync(runId)`; это основа
  для перепарсинга пропущенного после исправления.

## Хранение

Контракты в `Kumo.Abstractions.Storage`: `IKumoStore` (run'ы, очереди, журналы, позиции),
`IKumoTransaction`, `IRawStore`. Реализация одна — на EF Core (`Kumo.Storage.EntityFramework`):
`EfKumoStore`, `EfRawStore`, `KumoDbContext`. Всё через DI: контексты — `IDbContextFactory<KumoDbContext>`
с пулом, различия баз — `IKumoStorageDialect` (доступ к записи и чтению, действия до миграций и после удаления).
SQLite: запись по очереди (один писатель), файл в WAL читает рядом с ней без очереди; база в памяти —
одно соединение, поэтому по очереди всё. Замок записи нереентерабельный: запись хранилища внутри
открытой транзакции ждала бы сама себя, поэтому через минуту ожидания пишется warning. Run удаляется
пачками по 1000 строк, каждая — отдельным заходом к писателю, чтобы не стопорить идущие run'ы.
Провайдер регистрирует их сам: `services.AddKumoSqlite(configuration)` (строка `ConnectionStrings:Kumo`,
`Data Source=:memory:` — в памяти), `AddKumoSqlite("kumo.db")`, `AddKumoSqliteInMemory()`,
`AddKumoSqliteConnectionString(...)`,
Postgres — на этапе 5 (`NpgsqlDataSource`). Схема — миграции EF в проекте провайдера (`dotnet ef`,
локальный инструмент в `dotnet-tools.json`), применяются явно при старте: `await services.MigrateKumoAsync()`.
Время берётся из `TimeProvider` в контейнере. Общие контрактные тесты
(`KumoStoreContract`, `RawStoreContract`) — в `Kumo.Storage.Contracts.Tests`, их наследует тестовый
проект каждого провайдера.

```
Runs          (Id, Pipeline, Status, StartedAt, FinishedAt, Pinned)
Requests      (Id, RunId, Site, Request, Fingerprint, Priority, Status, Attempts,
               NextAttemptAt, LeasedUntil, ParentStage, ParentSeq, LastError)    -- очереди сайтов
StageItems    (RunId, Stage, Seq, Type, Payload, ParentStage, ParentSeq)         -- журналы
StageOffsets  (RunId, Consumer, Partition, LastSeq)                              -- позиции
RawBodies     (Key, RunId, Body)                                                 -- тела ответов (brotli)
```
Время хранится в UTC-тиках (`long`): сравнивается и сортируется одинаково во всех провайдерах.

- **Очередь:** `Pending → Leased → Done | Rejected | Failed`; `Retry` возвращает в `Pending`
  с `next_attempt_at`. Выдача — по приоритету, затем FIFO. **Аренда с истечением:** если процесс умер,
  его запросы сами вернутся в очередь, когда аренда истечёт — отдельный «сброс при Resume» не нужен,
  и это же работает для нескольких нод. При штатной остановке (отмена, ошибка) runner сразу отпускает
  свои аренды, ждать приходится только после настоящего падения процесса.
- **Дедупликация** по отпечатку в пределах `(run, site)`: метод + нормализованный URL (схема и хост
  в нижнем регистре, без порта по умолчанию и фрагмента, параметры query отсортированы) + тип страницы +
  тело. В очередь попадают только абсолютные URL: относительные разрешаются от родительской страницы.
- **Журналы:** у каждого этапа свой, `seq` с 1 и подряд, без пропусков (контракт хранилища: по позиции потока
  считается, сколько шаг прочитал). Страницы сайта лежат в журнале своего типа
  (`<site>:<PageType>`), поэтому процессор читает только свои страницы без фильтрации.
  Родитель — `EntryRef(stage, seq)`, он может быть в другом журнале (карточка → листинг).
- **Транзакции:** выход процессора, запросы навигатора, завершение запроса и сдвиг позиции —
  всё в одной транзакции; без `Commit` ничего не меняется. Неуспешная транзакция не оставляет
  частичных изменений.
- **Имена типов** в журнале и очереди: `[KumoType("shop.product")]` или полное имя типа.
  Переименовал класс — поставь атрибут со старым именем, и старые run'ы читаются.
- **`TypeRegistry` собирается при старте и не меняется** (`FrozenDictionary` в обе стороны): типы страниц
  и данных берутся из пайплайна (`Start<T>`, входы и выходы процессоров и навигаторов), плюс все конкретные
  наследники `Page` из тех же сборок (страницы, которые только сохраняются, в сигнатурах не видны),
  плюс явное `RegisterType<T>()`. Конфликт имён — ошибка при сборке пайплайна; незарегистрированный тип —
  понятная ошибка при добавлении в очередь, до записи.
- **Тела ответов в той же базе**, сжатые brotli, привязаны к run'у внешним ключом: удаление run'а
  одним `DELETE` удаляет и очередь, и журналы, и позиции, и тела.
  Закреплённые run'ы (`pinned`) политика хранения не трогает. SQLite создаётся с
  `auto_vacuum = INCREMENTAL`, чтобы файл уменьшался после удаления. Для больших объёмов в Postgres
  (~80 ГБ/мес) `IRawStore` можно заменить на внешнее хранилище (S3) без изменений в ядре.
- **SQLite:** доступ по очереди (запись в SQLite и так одна), in-memory база живёт на одном соединении;
  транзакция держит базу от начала до конца, поэтому транзакции должны быть короткими — обработка
  до транзакции, в ней только запись.
- **EF + SQL.** EF — схема, миграции и редкие операции (run'ы, чтение, счётчики). Горячие операции —
  одной SQL-командой через тот же контекст и транзакцию (`Queue`, `Journal`): добавление в очередь
  (`ON CONFLICT DO NOTHING`), выдача (`UPDATE … RETURNING`), запись в журнал (`MAX(seq) + 1`),
  позиция (`ON CONFLICT DO UPDATE`). Идентификаторы в кавычках — SQL общий для SQLite и Postgres.
- **Сущности** — внутренние модели строк с приватными сеттерами и конструкторами; правила переходов
  запроса собраны в `Queue`, а не разбросаны по коду.
- **Выдача без сканирования:** истёкшие аренды возвращаются в `Pending` отдельной командой, выдача берёт
  только `Pending`; индекс `(RunId, Site, Status, Priority DESC, Id)` совпадает с порядком выдачи.
  Условие с `OR` (ожидает или аренда истекла) заставляло базу читать всю очередь сайта.
- **Пропускная способность** (SQLite в файле): запись в журнал + позиция ~7–9 тыс. транзакций/с,
  добавление в очередь ~12 тыс./с, выдача + завершение ~2.3 тыс./с. Это на порядки больше скорости обхода.
  Sink пишет пачками: до `Batch(n)` записей (по умолчанию 100) на вызов и один коммит позиции на пачку.

**Устройство runner'а:** `KumoRunner` — только точки входа (`IKumoRunner`). Один run — это `RunExecution`:
стартовые запросы, позиции, потребители и загрузчики, цикл опроса, остановка и финальный статус.
Завершение этапов считает `StageCompletion` (сайт: очереди пусты и навигаторы дочитали, с повторной
проверкой, чтобы не пропустить запросы, положенные между проверками; шаг: источник завершён и дочитан).
Захват run'а в процессе и смена статуса в транзакции — `RunClaims`, статистика и сводка — `RunStatistics`,
удаление по хранению — `RunRetention`. Ошибка на записи журнала уходит в `IKumoExceptionHandler`
(по умолчанию пропуск с записью в `Failures`).

*План:* `LISTEN/NOTIFY` (или Channel внутри процесса) как сигнал «появились данные» вместо опроса раз в
`PollInterval`. Сами данные всегда читаются из БД.

## Целевой API

### Страницы и данные

```csharp
// Page Object: селекторы сайта живут в странице
public sealed class CatalogPage : HtmlPage
{
    public string Title => Document.RequiredText("h1");
    public IEnumerable<string> ProductLinks => Document.Links(".product a");
    public string? NextPage => Document.Link(".next");
}

public sealed class ProductPage : HtmlPage
{
    public string Sku => Document.RequiredText(".sku");
    public string Brand => Document.RequiredText(".brand");
    public decimal Price => Document.RequiredNumber(".price");
}

public sealed class ProductApiPage : JsonPage<ProductDto>;     // API магазина отдаёт JSON

public record ProductLink(string Url);
public record Article(string Sku, string Brand, decimal Price, string? Category);
public record PriceChange(string Sku, decimal Old, decimal New);
```

### Навигаторы

```csharp
public sealed class CatalogLinks : IProcessor<CatalogPage, Request>
{
    public async IAsyncEnumerable<Request> ProcessAsync(CatalogPage page, CancellationToken ct)
    {
        foreach (var href in page.ProductLinks)
            yield return Request.Get<ProductPage>(href);     // → Queue<ProductPage>
        if (page.NextPage is { } next)
            yield return Request.Get<CatalogPage>(next);     // → Queue<CatalogPage>
    }
}
```

### Процессоры

```csharp
// процессор интерпретирует: нормализация, сборка из страницы и Parent
public class ArticleCardParser : IProcessor<ProductPage, Article>
{
    public async IAsyncEnumerable<Article> ProcessAsync(ProductPage page, CancellationToken ct)
    {
        yield return new Article(
            Sku:      Articles.Normalize(page.Sku),          // "OC 90" → "OC90"
            Brand:    Brands.Normalize(page.Brand),          // "Mahle Original" → "MAHLE"
            Price:    page.Price,
            Category: page.ParentAs<CatalogPage>()?.Title);
    }
}

public class ApiArticleParser : IProcessor<ProductApiPage, Article>
{
    public async IAsyncEnumerable<Article> ProcessAsync(ProductApiPage page, CancellationToken ct)
    {
        yield return new Article(page.Document.Sku, page.Document.Brand, page.Document.Price, null);
    }
}
```

### Свой формат страницы

```csharp
public sealed class XmlParser : IPageParser<XDocument>
{
    public XDocument Parse(Response response) => XDocument.Load(new MemoryStream(response.Body.ToArray()));
}

public abstract class XmlPage : Page<XDocument>
{
    protected override IPageParser<XDocument> Parser { get; } = new XmlParser();
}

public sealed class SitemapPage : XmlPage;
```

### Sinks и точки расширения

- **Контракт:** `WriteAsync(IReadOnlyList<SinkItem<T>>)` — пачка элементов с происхождением (`ItemOrigin`: run,
  журнал, seq; `Key` — стабильный ключ для upsert, тот же после падения и продолжения, новый после
  перепарсинга шага); `CompleteAsync` — один раз на экземпляр, когда run закончился успешно (при `Failed`
  и `Cancelled` не вызывается; бросил — run `Failed`, при продолжении вызывается снова). Поштучный sink —
  наследник `ItemSink<T>`.
- **Сбой пачки:** `Retry` — вся пачка ещё раз; `Skip` — пачка дробится на одиночные записи, у каждой свои
  решения и своя строка в `Failures`, чтобы один битый элемент не утянул остальные; `Stop` — run `Failed`.
- **Файловые sink'и** (`FileSink<T>`: `JsonLinesSink<T>`, `CsvSink<T>`): run пишется в `{path}.{run}.part`
  и переименовывается в `path` только при успехе — старый файл цел до конца run'а, упавший его не трогает,
  продолжение дописывает тот же `.part` (оборванная падением строка отрезается), run без записей файл не
  трогает. Один экземпляр на файл: `SaveTo<FileSink>()` с `Parallelism > 1` — ошибка сборки. CSV — RFC 4180,
  заголовок из свойств, invariant-числа, ISO-даты, коллекции JSON-строкой. UTF-8 без BOM.
- **Sink над страницами:** `site.SaveTo(ISink<TPage>)` / `site.SaveTo<TPage, TSink>()` — страницы сайта прямо
  в sink, с телом из хранилища ответов, без копии в журнал (картинки, PDF, сырой HTML); пачка по умолчанию 10.
  `BodyFilesSink<TPage>(папка, имя)` пишет тело каждой страницы в свой файл через `.part` и переименование;
  имя не может выйти за папку.

```csharp
public class PostgresArticleSink(NpgsqlDataSource db) : ISink<Article>
{
    // пачка — одним запросом; Origin.Key стабилен при повторе после падения
    public async ValueTask WriteAsync(IReadOnlyList<SinkItem<Article>> batch, CancellationToken ct) { /* upsert по Sku */ }

    // run закончился успешно: сбросить буфер, переключить таблицу и т.п.
    public ValueTask CompleteAsync(SinkCompletion completion, CancellationToken ct) => default;
}

public class LogSink(ILogger<LogSink> log) : ItemSink<Article>     // поштучный sink
{
    protected override ValueTask WriteAsync(Article item, ItemOrigin origin, CancellationToken ct) { ... }
}

public class SiteComLimiter : IRequestLimiter
{
    public ValueTask<IDisposable> AcquireAsync(Request request, CancellationToken ct) { ... }
    public void Report(Request request, ResponseVerdict verdict) { /* Blocked → притормозить */ }
}

// классификатор в цепочке сайта: видит вердикт до него и возвращает его или свой
public class ForbiddenIsRateLimit : IResponseClassifier
{
    public ResponseVerdict Classify(FetchOutcome o)
        => o.Response?.StatusCode == 403
            ? ResponseVerdict.Blocked("403 rate limit") with { RetryAfter = TimeSpan.FromSeconds(5) }
            : o.Verdict;
}

public class CaptchaDetector : IResponseClassifier
{
    public ResponseVerdict Classify(FetchOutcome o)
        => o.Verdict.Kind == ResponseVerdictKind.Accept && Contains(o.Response!, "g-recaptcha")
            ? ResponseVerdict.Blocked("captcha")
            : o.Verdict;
}

public class MyProxies : IProxyProvider { ... }
public class MyAgents  : IUserAgentProvider { ... }
```

### Конфигурация и пайплайн

```csharp
services.AddKumoPostgres(configuration);      // этап 5; сейчас AddKumoSqlite(configuration) / AddKumoSqlite("kumo.db") / AddKumoSqliteInMemory()

services.AddKumo(k => k
    .AddPipeline("autoparts", p =>
    {
        p.KeepLastRuns(10).KeepFor(TimeSpan.FromDays(30));

        var site = p.Site("site", s => s
            .Start<CatalogPage>("https://site.com/catalog")
            .SetLimiter<SiteComLimiter>()
            .SetProxies("proxies.json")                             // или SetProxyProvider<MyProxies>()
            .SetUserAgents("agents.json")
            .UseClassifier<DefaultResponseClassifier>()
            .UseClassifier<ForbiddenIsRateLimit>()
            .UseClassifier<CaptchaDetector>()
            .Queue<ProductPage>(q => q.Priority(10).MaxRps(1)));    // план: карточки — раньше и медленнее

        site.Navigate<CatalogLinks>();                              // каталог, пагинация, карточки

        var articles = site.Process<ArticleCardParser, Article>(o => o
            .Streaming()
            .Parallelism(4));

        articles.SaveTo<PostgresArticleSink>();

        // простая логика — лямбдой, с обязательным именем
        articles.Where("in-stock", a => a.Price > 0)
                .Select("price-feed", a => new PriceFeedRow(a.Sku, a.Price))
                .SaveTo<CsvSink<PriceFeedRow>>();
        articles.Process<PriceChangeDetector, PriceChange>()
                .SaveTo<TelegramNotifier>();
    })

    // сайт, который стартует с данных другого этапа
    .AddPipeline("cards-from-links", p =>
    {
        var catalog = p.Site("catalog", s => s.Start<CatalogPage>("https://site.com/catalog"));
        catalog.Navigate<CatalogLinks>();
        var links = catalog.Select("links", (ProductPage page) => new ProductLink(page.Url.ToString()));

        p.Site("cards", s => s.SetLimiter<SiteComLimiter>())        // общий лимит с каталогом
            .StartFrom(links, l => Request.Get<ProductPage>(l.Url))   // по умолчанию ждёт все ссылки
            .Process<ArticleCardParser, Article>()
            .SaveTo<PostgresArticleSink>();
    }));
```

**Пайплайн классом** — основной способ; лямбда остаётся для тестов и разовых скриптов:
```csharp
public sealed class AutopartsPipeline : IPipelineDefinition
{
    public string StableName => "autoparts";     // хранится с run'ами, при переименовании класса не меняется

    public void Define(PipelineBuilder p) => p.Site("site", ...).Navigate<CatalogLinks>()...;
}

services.AddKumo(k => k
    .AddPipeline<AutopartsPipeline>()            // из DI: конструктор может принять IConfiguration, IOptions<T>…
    .RunOnStart<AutopartsPipeline>());

await runner.RunAsync<AutopartsPipeline>();      // так же ResumeAsync<T>, CleanupAsync<T>
```
- Имя пайплайна уникально, кто бы его ни занял (класс или лямбда): повтор — ошибка с обоими владельцами.
  Один класс может задать несколько пайплайнов (`AddPipeline(new SupplierPipeline("a"))`,
  `AddPipeline(new SupplierPipeline("b"))`); тогда `RunAsync<T>` и `RunOnStart<T>` — ошибка
  неоднозначности, запуск по имени. `RunAsync<T>` для незарегистрированного типа — ошибка.
- **Пайплайны описываются из готового провайдера**, при первом обращении (старт хоста, первый `RunAsync`):
  `AddKumo` только запоминает объявления. Поэтому `AddPipeline<T>()` создаёт определение через DI — его
  конструктор может принять конфигурацию, `IOptions<T>`, синглтоны (scoped — нет: определение живёт весь
  процесс), и создаётся оно один раз. Ошибки описания (повтор имён, циклы, `RunOnStart` на неизвестный
  пайплайн, нет зависимости) всплывают при старте приложения, а не в `AddKumo`. `AddPipeline(instance)` —
  для определения, собранного вручную. HTTP-клиенты сайтов настраиваются лениво, по тем же описаниям.

### Запуск

```csharp
await app.Services.MigrateKumoAsync();                             // схема хранилища, один раз при старте
var runner = app.Services.GetRequiredService<IKumoRunner>();

var run = await runner.RunAsync("autoparts");                      // новый run, до конца
await runner.ResumeAsync(run.Id);                                  // продолжить после падения
await runner.ResumeAsync("autoparts");                             // последний run пайплайна
await runner.ResumeAsync(run.Id, new ResumeOptions { ReleaseLeases = true }); // старый процесс точно мёртв
await runner.ReprocessAsync(runId);                                // отставшие шаги догоняют по raw, без сети
await runner.ReprocessAsync(runId, from: "parser-v2");             // этот шаг и всё после него — заново
await runner.PinAsync(runId);                                      // не удалять по политике хранения
await runner.CleanupAsync("autoparts");                            // удалить run'ы по политике хранения
var stats = await runner.GetStatsAsync(runId);                     // очереди, выход шагов, сбои
```

- **Перепарсинг** (`ReprocessAsync`) — только для `Completed` run'а, по сохранённым страницам, без сети:
  загрузчики, навигаторы и `StartFrom` не запускаются, сайты сразу считаются завершёнными. Без `from`
  догоняют шаги, которые отстали (добавленный шаг читает журнал с нуля, остальные стоят на месте).
  С `from` этот шаг и все, кто читает его выход (прямо или через цепочку), сбрасываются одной транзакцией
  (журнал, позиции, сбои) и считаются заново; sink'и получат элементы ещё раз, поэтому upsert. Переименовали
  шаг — перепарсинг `from` него, иначе шаги после него остались бы с позициями старого журнала. `from`
  навигатора или цепочка до `StartFrom` — ошибка: им нужна сеть. Run на время перепарсинга `Running`,
  в конце снова `Completed` (или `Failed`/`Cancelled`).
- **Продолжить можно** `Running` (процесс умер), `Cancelled` и `Failed`; `Completed` — ошибка.
- **Стартовые запросы** добавляются и при продолжении: уже стоящие в очереди отсекаются по отпечатку,
  новые `Start(url)` пайплайна скачаются.
- **Аренды умершего процесса** по умолчанию ждём до истечения; `ReleaseLeases` отпускает их сразу.
- **Изменения пайплайна:** новый шаг читает источник с нуля, удалённый не запускается, переименованный
  сайт бросает свою очередь.
- **Один процесс на run:** в одном процессе повторный запуск идущего run'а — ошибка; защита между
  процессами (аренда run'а с heartbeat) — этап 5. `Resume` и `Reprocess` сначала занимают run в процессе,
  затем одной транзакцией переводят его в `Running` только из ожидаемого статуса (у перепарсинга — вместе
  со сбросом шагов): run, изменившийся с момента чтения, не тронется.

**Вместе с приложением** (generic host):
```csharp
builder.Services.AddKumo(k => k
    .AddPipeline("autoparts", ...)
    .RunOnStart("autoparts", o => o.StopApplicationWhenDone = true));
```
- `BackgroundService` запускает пайплайн при старте; по умолчанию продолжает последний незавершённый run
  (`ResumeUnfinished`, можно выключить; `ReleaseLeases` как у `ResumeAsync`). `Failed` тоже продолжается:
  при сбое sink'а или хранилища их повторы начинаются заново, а новый run упал бы так же и потерял прогресс.
  Исключение — run, упавший на `JournalFormatException`: он помечен `Incompatible`, вместо него начинается
  новый (warning в лог). Новый run тут выручает, потому что его журналы пусты. Старый можно доделать вручную
  (`ResumeAsync(runId)`) после `[KumoType]` или nullable-поля; продолжение снимает пометку.
- Остановка приложения (Ctrl+C) отменяет run → `Cancelled`, аренды отпускаются, следующий старт продолжает.
- `StopApplicationWhenDone`: приложение останавливается, когда все такие run'ы закончились; упавший run
  ставит код выхода 1. Без него приложение продолжает работать (например, рядом с API).
- Миграцию схемы приложение вызывает само перед `RunAsync` хоста: Kumo не знает про провайдер хранилища.

### Тесты без сети и БД

```csharp
using Kumo.Tests.Base;

// процессор
var page = Page.FromFile<ProductPage>("Fixtures/product.html", "https://site.com/p/1");
var items = await new ArticleCardParser().ProcessAsync(page, ct).ToListAsync(ct);
Assert.Equal("0986452041", items[0].Sku);

// навигатор — тот же процессор, на выходе запросы
var catalog = Page.FromFile<CatalogPage>("Fixtures/catalog.html", "https://site.com/catalog");
var requests = await new CatalogLinks().ProcessAsync(catalog, ct).ToListAsync(ct);
Assert.Contains(requests, r => r.PageType == typeof(ProductPage));
```

## Сэмпл

`src/Kumo.Samples.Shop` — тестовый магазин webscraper.io (статическая версия):
главная → категория → листинг с пагинацией → карточка товара. Навигаторы `HomeLinks`, `CategoryLinks`,
`ListingLinks` и процессор `ProductProcessor`. Тесты в `Kumo.Samples.Shop.Tests` работают на сохранённых
страницах из `Fixtures/` и служат образцом тестирования своих скраперов.

## На будущее

Дизайн всё это допускает; ядро ради этого менять не придётся.

- Мульти-нодовость: очередь по типу страницы как единица распределения, Redis-лимитер,
  `FOR UPDATE SKIP LOCKED`, `LISTEN/NOTIFY`.
- JS-рендеринг: `IFetcher` на Playwright, включается для очереди отдельного типа страницы.
- robots.txt, повторный обход по расписанию.
- Внешняя запись в очередь (список артикулов из файла → `Queue<SearchPage>`).
- Разбивка потоков по ключу (`hash(key) % n`).
- Смена `Parallelism` внутри run: старые потоки добегают до общей точки, затем новое n.
- Тела ответов во внешнем хранилище (S3) для Postgres при больших объёмах.
- **Быстрый разбор HTML.** AngleSharp строит полный DOM: ~0.4 мс и ~300–400 КБ аллокаций на страницу
  в 30 КБ (DOM в 10–15 раз больше HTML). При обходе это не важно, при перепарсинге больших run'ов — важно.
  Оба варианта — отдельные форматы страниц рядом с `HtmlPage`, выбираются для каждого типа страницы:
  - **свой индекс тегов** (`FastHtmlPage`): токенизатор + плоский список тегов со ссылками на исходную
    строку, без объекта на узел; все CSS-селекторы, свойства страницы остаются ленивыми.
    Ожидаемо в 10–20 раз меньше памяти и в несколько раз быстрее;
  - **потоковое извлечение** (`StreamHtmlPage`): один проход по токенам, DOM не строится. Пути объявляются
    заранее атрибутами на свойствах страницы (`[Text(".caption .title")]`), план строится один раз на тип.
    Только селекторы, решаемые «до» элемента (потомок/ребёнок, классы, id, атрибуты, `:nth-child`, `+`, `~`);
    без `:has`, `:last-child`, `:nth-last-child` и навигации от найденного элемента. Главная сложность —
    эмуляция правил HTML5 для кривой разметки (неявные закрытия тегов, таблицы).
- **Разбор один раз на всех потребителей.** Сейчас каждый потребитель разбирает страницу сам.
  Вариант A — кеш разобранных страниц по `(run, seq)` с общим разбором для одновременных запросов,
  бюджетом памяти и TTL; работает при любом порядке, экономит, когда потребители идут вместе.
  Вариант B — общий читатель для потребителей на одной позиции (отстающие догоняют сами).
  Условие для обоих: документ только для чтения. Решать по метрике повторных разборов в статистике run.
- **Декларативные правила навигации** — навигатор, собранный из правил (селекторы или шаблоны URL)
  вместо класса. Движок видит обычный навигатор. Подходит для типовых сайтов «каталог → пагинация → карточки».

  ```csharp
  site.Navigate<ListingPage>(r => r
      .Follow<ProductPage>(".thumbnail a.title")
      .Follow<ListingPage>("a.page-link[rel=next]"));
  ```
