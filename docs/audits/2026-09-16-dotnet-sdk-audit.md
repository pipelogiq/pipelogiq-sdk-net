# Аудит .NET SDK перед исправлениями и Java-портом

> Исторический baseline до исправлений. Текущее поведение и миграция: [hardening-migration](../hardening-migration.md); проверка: [verification](../verification.md). Номера строк ниже относятся к исходному состоянию.

Дата: **2026-09-16**. SDK: `0.5.0-preview.1`, commit `6f2dec916243b53bb280b700cd710ae603311627`. Сопоставленный сервер: commit `69b3a1f38a891d2f489dd412fccfe81e7d50ce94` из соседнего репозитория `pipelogiq`.

Проверены все семь библиотечных проектов, 26 операций API-клиента, оба runner, Agent, Redis/Postgres, Testing, шесть SDK-примеров, CI/pack и связанные серверные контракты. Сервер/UI изучались в местах взаимодействия с SDK и keywords; это не отдельный полный аудит всей платформы.

**Вывод:** SDK пока содержит ошибки в основных сценариях и не должен становиться эталоном побайтового Java-порта без исправлений. Удаление keywords — отдельное решение о модели метаданных, менее срочное, чем контракты создания, потеря контекста/доставок и проверки AI-операций.

Производственный код, конфигурация, тесты и сервер не изменялись. Добавлены этот отчёт, документация keywords/context и ссылка на неё в README. Исправления ниже — рекомендации, не выполненные изменения.

## Метод и степень подтверждения

* **R** — воспроизведено локально на .NET 8 с реальными исходниками SDK и изолированными fake dependencies либо командой build/test/pack. Это не запуск рабочего сервера.
* **S** — подтверждено сопоставлением веток исходников SDK и сервера. Полный интеграционный сценарий ещё требуется.
* **I** — дополнительный риск: для окончательного вывода нужен интеграционный тест, отдельно от списка подтверждённых находок.
* **P1** — исправить до использования сценария в production и до переноса его в Java. **P2** — функциональная/эксплуатационная ошибка. **P3** — улучшение API/документации или границ поведения. Приоритет не является CVSS-оценкой.

Live Pipelogiq, RabbitMQ, PostgreSQL, Redis, Telegram и LLM не вызывались. Не проводились нагрузочный тест реального кластера, fuzzing или оценка фактической эксплуатации security-проблем. Отсутствие других находок не доказывает отсутствие других ошибок.

## Результаты команд

Использован временно установленный SDK **8.0.425**: `/tmp/pipelogiq-sdk-audit-20260916/dotnet8/dotnet`; системная установка не менялась. Первоначальный запуск системным SDK 10 скомпилировал tests, но testhost не стартовал из-за отсутствия runtime 8. После локальной установки проверка повторена на точном .NET 8.

| Проверка | Результат |
|---|---|
| `dotnet build PipelogiqSdk.sln -c Release` | Успех |
| `dotnet test PipelogiqSdk.sln` на .NET 8, Debug и Release | **108 passed, 0 failed, 0 skipped** в каждой конфигурации |
| Отдельная сборка HttpWorker | Успех |
| Отдельная сборка InsuranceClaimWorkflow | Успех |
| Отдельная сборка ProductionWorker | Успех |
| Отдельная сборка SmartExpenseAgent | Успех |
| Отдельная сборка MinimalWorker | Ошибка **CS1503**, typed handler не подходит перегрузке регистрации |
| Отдельная сборка WorkerAndPipelineHost | Ошибки **CS0234/CS0246**, отсутствует reference на Agent |
| `dotnet pack PipelogiqSdk.sln -c Release --no-build` | Ошибка **NU5039** для трёх examples, пытающихся паковаться без README |
| Пакеты семи библиотек в том же pack | Все семь `.nupkg` созданы локально; это не делает общий pack успешным |
| `dotnet list ... package --vulnerable --include-transitive` | В ProductionWorker обнаружен OpenTelemetry.Api 1.9.0 с advisory; для библиотечных проектов findings feed не выдал |

Команды и логи лежат в `/tmp/pipelogiq-sdk-audit-20260916`. Repro Core: `/tmp/pipelogiq-core-audit`; runtime: `/tmp/pipelogiq-runtime-audit-20260916`; Agent: `/tmp/pipelogiq-agent-audit-20260916`. Эти временные файлы не являются добавленными regression tests и могут быть удалены ОС.

## Контракты API и настройки

### F01 · P1 · R+S — idempotent create и schedules отправляют несовместимые DTO

`WithIdempotencyKey(...).SendAsync()` сериализует `Stages[].StageId/PipelineId`; strict server DTO `StageCreate` их не содержит. `ScheduleBuilder.ApplyAsync()` дополнительно отправляет `Definition.Id/CreatedAt`. Проверен реальный JSON SDK и Go strict decoder с соответствующей схемой: ошибки `unknown field "StageId"` / `unknown field "Id"`. Endpoint выполняет strict decode до бизнес-обработки, поэтому стандартные запросы отклоняются с 400.

**Исправление:** разделить request/response/internal DTO. Ввести узкие `StageCreateRequest`, `PipelineCreateRequest`, `ScheduleDefinition`; проверять фактические payloads серверными схемами. Одного изменения naming policy недостаточно.

Источники: [PipelogiqApiClient.cs:91](../../src/Pipelogiq.Sdk.Core/Api/PipelogiqApiClient.cs#L91), [ScheduleBuilder.cs:261](../../src/Pipelogiq.Sdk.Core/Builders/ScheduleBuilder.cs#L261), [server external.go:324](../../../pipelogiq/apps/go/internal/api/external.go#L324), [external_schedules.go:81](../../../pipelogiq/apps/go/internal/api/external_schedules.go#L81), [StageCreate](../../../pipelogiq/apps/go/internal/types/api.go#L28).

### F02 · P1 · R+S — schedule definition содержит runtime trace и credentials

Две сборки одного неизменённого ScheduleBuilder генерируют разные `traceparent`. Definition целиком входит в server fingerprint; после исправления F01 повторный deploy начнёт менять version/nextRunAt вместо обещанного no-op. Кроме того, definition включает API key; server сохраняет его и sensitive context как raw definition. Это **латентная** проблема за текущим strict-wire отказом F01: стандартный SDK-запрос сейчас не достигает сохранения, но wire-fix без очистки откроет этот путь.

**Исправление:** отделить бизнес-definition от credentials и trace конкретного запуска. Создавать trace при firing; secret references/передачу sensitive context и redaction definition согласовать с сервером. Не добавлять raw Definition в response DTO без этого решения.

Источники: [BaseBuilder.cs:119](../../src/Pipelogiq.Sdk.Core/Builders/BaseBuilder.cs#L119), [PipelineBuilder.cs:159](../../src/Pipelogiq.Sdk.Core/Builders/PipelineBuilder.cs#L159), [server canonicalization:446](../../../pipelogiq/apps/go/internal/api/external_schedules.go#L446), [schedule persistence:122](../../../pipelogiq/apps/go/internal/store/schedule.go#L122).

### F03 · P1 · R+S — глобальная и shared-HTTP авторизация смешивает приложения

Конструктор с `HttpClient` и явными options A может подмешать `GlobalRunnerContext.Token=C`: запрос несёт `X-API-Key:A` и `Authorization:Bearer C`. Server предпочитает bearer. Два API-клиента A/B поверх одного HttpClient также накапливают оба API key в `DefaultRequestHeaders`. Повторная регистрация host меняет глобальные options, несмотря на комментарий set-once.

**Исправление:** убрать ambient auth из отправки; хранить immutable credentials у конкретного клиента и устанавливать их на `HttpRequestMessage`. Не менять credentials чужого HttpClient. Добавить тесты нескольких приложений/hosts в одном процессе.

Источники: [PipelogiqApiClient.cs:27](../../src/Pipelogiq.Sdk.Core/Api/PipelogiqApiClient.cs#L27), [BaseApiClient.cs:55](../../src/Pipelogiq.Sdk.Core/Api/BaseApiClient.cs#L55), [GlobalRunnerContext](../../src/Pipelogiq.Sdk.Core/Execution/GlobalRunnerContext.cs), [server extractAPIKey](../../../pipelogiq/apps/go/internal/api/external.go#L1346).

### F28 · P2 · R+S — ScheduleBuilder имеет несколько несогласованных API

* `SetApiKey(B)` меняет body, но transport продолжает отправлять header A. Schedule endpoints авторизуются по header. Это не универсальный отказ обычного PipelineBuilder: legacy create использует body key, idempotent create отдельно задаёт header.
* `WithAction("work", "Handler", new StageOptions { MaxRetries=9 })` сериализует options как **Input**, а `Options=null`. В PipelineBuilder нужные overloads уже есть; в ScheduleBuilder их нет.
* Builder всегда отправляет `Skip/None`, хотя backend умеет сохранять dashboard-policy, когда поле omitted. Неявные defaults способны перезаписать настройки UI.
* `OverlapPolicy` не содержит серверный `Allow`; ScheduleResponse не предоставляет возвращаемый сервером Definition. Его добавление зависит от F02.

**Исправление:** симметричные overloads, per-request auth, optional policy values с явным default policy, полный безопасный response contract. После F01 проверить настоящий create→edit в UI→apply→get цикл.

Источники: [ScheduleBuilder.cs:26,181,235,257](../../src/Pipelogiq.Sdk.Core/Builders/ScheduleBuilder.cs), [ScheduleContracts.cs:108](../../src/Pipelogiq.Sdk.Core/Contracts/ScheduleContracts.cs#L108), [server omitted policies:383](../../../pipelogiq/apps/go/internal/api/external_schedules.go#L383).

### F29 · P2 · S — общие worker options и shutdown DTO обещают лишнее

HTTP bootstrap отправляет лишь WorkerName и handlers; явно заданные InstanceId/Version/Environment/Capabilities/Metadata теряются. Shutdown DTO отправляет State/Message/Metadata, но server принимает WorkerId/Reason: причина завершения молча пропадает у обоих runner. `ApiTimeout` документирует продление на long poll, которого клиент не делает; значение меньше waitSeconds обрывает штатный pull.

**Исправление:** общий bootstrap mapper, точный shutdown request, корректная long-poll timeout policy и тесты optional fields. Альтернатива — раздельные options с честной поддержкой полей, а не молчаливое игнорирование.

Источники: [HttpPipelineRunner.cs:151](../../src/Pipelogiq.Sdk.Http/Runner/HttpPipelineRunner.cs#L151), [WorkerShutdownRequest](../../src/Pipelogiq.Sdk.Core/Contracts/WorkerShutdownRequest.cs), [server shutdown type:358](../../../pipelogiq/apps/go/internal/types/api.go#L358), [PipelogiqRunnerOptions.cs:29](../../src/Pipelogiq.Sdk.Core/Configuration/PipelogiqRunnerOptions.cs#L29).

### F30 · P2 · S — LogBuilder наследует неработающие методы context

`AddContextItem` и `AddSensitiveContextItem` вызываются, но Build не включает накопленные данные в LogDto. Keywords при этом отправляются. Удалить keywords без замены log-контракта означает потерять метаданные application logs.

**Исправление:** отделить общую логику авторизации от capability-specific builders. Убрать неработающие context-методы из LogBuilder с deprecation либо реализовать согласованный структурированный log contract. Нельзя считать нынешний вызов успешным сохранением context.

Источник: [LogBuilder.cs:38](../../src/Pipelogiq.Sdk.Core/Builders/LogBuilder.cs#L38).

## Исполнение, контекст и транспорт

### F04 · P1 · R — AddItem теряет значение и удерживает данные в static dictionary

`context.AddItem("x", value)` пишет в `ItemsByPipeline`, который не читается и не очищается. Executor сериализует другой объект — `context.Payload`. Следующая стадия не получает x, а статический словарь растёт по pipeline ID. Repro: `AddItem preserved: False`.

**Исправление:** удалить статический словарь и его блокировки; писать в контекст текущего execution. Один понятный API для записи и чтения context.

Источники: [PipelineContextBuilder.cs:13,23](../../src/Pipelogiq.Sdk.Core/StageHelper/PipelineContextBuilder.cs), [StageExecutor.cs:46](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L46).

### F05 · P1 · R — executor стирает возвращённые context/logs и новые sensitive flags

`result.ContextItems` и `result.Logs` безусловно заменяются. Новое секретное значение, записанное в Payload и помеченное sensitive в result, отправляется с `isSensitive=false`, потому что converter учитывает лишь входящие флаги. Значение, переданное только через result, исчезает. Входящие sensitivity flags сохраняются правильно. Явно возвращённые Logs также теряются.

**Исправление:** определить ownership/merge результата и execution context; сохранять явные значения и чувствительность консервативно. Добавить API `PutSensitive`/эквивалент на execution context. Не оставлять публичные result-поля, которые runtime молча игнорирует.

Источники: [StageExecutor.cs:46](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L46), [PayloadConverter.cs:43](../../src/Pipelogiq.Sdk.Core/Execution/PayloadConverter.cs#L43), [server redaction](../../../pipelogiq/apps/go/internal/types/redaction.go).

### F06 · P1 · R+S — full context snapshots теряют параллельные обновления; удаления не передаются

Две стадии получают `{a:0,b:0}`. A меняет a, B меняет b. SDK возвращает оба полных snapshots; server последовательно делает per-key upsert. Итог `{a:0,b:1}` вместо `{a:1,b:1}`. Repro использует фактические SDK snapshots и ту же merge-модель. Кроме того, `Payload.Remove(k)` не удаляет сохранённый сервером ключ: отсутствие item означает «не обновлять». Из-за этого critic rejection counter возвращается на следующем шаге после якобы выполненного сброса.

**Исправление:** delta/patch context с dirty tracking, явным removal/tombstone и правилом конфликтов одного ключа; учесть изменения вложенных объектов. До нового протокола сбрасывать технические counters явными значениями и тестировать server round-trip.

Источники: [StageExecutor.cs:46](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L46), [server upsert:1566](../../../pipelogiq/apps/go/internal/store/store.go#L1566), [critic clear:269](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentCriticHandler.cs#L269).

### F07 · P1 · R — нет DI scope на исполнение

Handler, зарегистрированный по типу, разрешается через root provider. Scoped DbContext при ValidateScopes=true вызывает исключение; при выключенной проверке root scope разделяется заданиями. Disposable transients могут удерживаться до завершения host. Repro получил `Cannot resolve ... from root provider ... requires scoped service`.

**Исправление:** execution scope с гарантированным Dispose/DisposeAsync; отдельно определить lifetime зарегистрированного готового instance. Исправить misleading comment в HTTP example.

Источник: [StageExecutor.cs:70](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L70).

### F08 · P1 · R — invalid JSON запускает handler с пустым DTO

Converter подавляет ошибку десериализации, executor создаёт default DTO через Activator. В repro input `"{"` привёл к вызову бизнес-handler с `Amount=0` и успешному результату. Для record без пустого конструктора появляется другая ошибка вместо понятной validation failure.

**Исправление:** различать отсутствующий input и невалидный input; при JSON/type mismatch не вызывать handler, возвращать terminal validation error. Не подменять ошибку пустым объектом.

Источники: [PayloadConverter.cs:68](../../src/Pipelogiq.Sdk.Core/Execution/PayloadConverter.cs#L68), [StageExecutor.cs:211](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L211).

### F09 · P1 · S — AMQP DLQ-режим может удалить доставку вместо retry

При processing failure и `DlqEnabled=true` .NET делает NACK(requeue:false). В стандартной topology проверенного server основная очередь не имеет DLX; retry делается явной публикацией в `<queue>.dlq` с confirm и последующим ACK. Поэтому NACK(false) выбрасывает доставку. `dlqEnabled/dlqTtlSec`, используемые SDK Ensure, не являются DLX arguments RabbitMQ. Сценарии: transient lease API error, ошибка публикации результата, отмена исполнения. При внешне настроенной broker policy поведение может отличаться; live broker не проверялся.

**Исправление:** согласовать retry topology. Публиковать в retry queue с confirm до ACK, а при неудаче requeue исходное сообщение; либо централизовать provisioning на сервере и убрать ложную гарантию Ensure.

Источники: [PipelineRunner.cs:680,1593](../../src/Pipelogiq.Sdk/Runner/PipelineRunner.cs), [server queue declare:587](../../../pipelogiq/apps/go/internal/mq/rabbit.go#L587), [server retry publish:401](../../../pipelogiq/apps/go/internal/mq/rabbit.go#L401).

### F10 · P1 · R — HTTP report использует истёкший первоначальный lease

Renewal меняет локальную expiry, report видит первоначальную. После долгого handler и первого 503 runtime прекращает retry завершённого результата, хотя lease продлена. Repro: initial lease 1s, handler 1.6s, successful renewal +5 min, result 503 → только одна попытка report и `requeue=true`.

**Исправление:** единый lease state для execution/report, актуальный deadline, сохранение результата до accepted либо доказанной потери lease. Пока lease действительна, повторять отправку сохранённого результата вместо повторного выполнения handler; после потери lease действует at-least-once семантика.

Источники: [HttpPipelineRunner.cs:279,421,426,498](../../src/Pipelogiq.Sdk.Http/Runner/HttpPipelineRunner.cs).

### F11 · P2 · R+S — HTTP result wire/disposition расходятся с AMQP и сервером

HTTP отправляет `AppendedStages[].Input=new {...}` как JSON object, а server ожидает string; AMQP предварительно нормализует этот input. Другой repro подтвердил: на result 400/403/404 HTTP всегда делает requeue, хотя server contract требует terminal ACK/drop. Это создаёт лишние redeliveries и в некоторых сценариях может привести к повторяющейся poison delivery; бесконечный цикл не гарантирован для каждого ответа.

**Исправление:** общий wire mapper, отдельный result `accepted/terminal/retryable/lostLease` вместо bool и соответствующие ACK-действия. Различать API append, где object input разрешён, и result-appended input, где нет.

Источники: [HttpPipelineRunner.cs:279,357,435](../../src/Pipelogiq.Sdk.Http/Runner/HttpPipelineRunner.cs), [AMQP normalization:822](../../src/Pipelogiq.Sdk/Runner/PipelineRunner.cs#L822), [server AppendedStage:40](../../../pipelogiq/apps/go/internal/types/messages.go#L40), [HTTP worker contract](../../../pipelogiq/docs/http-workers.md#L367).

### F12 · P2 · R+S — timeout и shutdown не дают обещанного bounded lifecycle

HTTP ждёт pumps через Task.WhenAll без ограничения времени, DrainGracePeriod не используется. Handler, игнорирующий cancellation, может удержать остановку навсегда. AMQP сначала отменяет linked execution token, затем пытается drain: cooperative handlers уже прерваны. Repro показал незавершённую execution task после timeout и stop; после отпускания handler вернул поздний success. Это не доказательство применения late result сервером, который имеет собственный fencing.

**Исправление:** разделить stop receiving, drain deadline и execution cancellation; ограничить ожидание, подавлять late results после timeout/lease loss. Безопасно hard-kill произвольный .NET handler нельзя; это ограничение следует документировать.

Источники: [HttpPipelineRunner.cs:117](../../src/Pipelogiq.Sdk.Http/Runner/HttpPipelineRunner.cs#L117), [PipelineRunner.cs:164,250,701](../../src/Pipelogiq.Sdk/Runner/PipelineRunner.cs).

### F13 · P2 · R — параллельное логирование повреждает List

PipelineLogger использует публичный mutable List без lock; объявленная блокировка не применяется. На .NET 8 из 160000 конкурентных записей в одном прогоне осталось 51177, включая 689 null; на другом runtime наблюдалось исключение List.AddWithResize. Точные числа зависят от планирования потоков.

**Исправление:** синхронизированная коллекция/lock и snapshot при формировании result; убрать публичное изменяемое поле. Проверять логирование из Task.WhenAll внутри одного handler.

Источник: [PipelineLogger.cs:15,37](../../src/Pipelogiq.Sdk.Core/StageHelper/PipelineLogger.cs).

### F31 · P2 · R — ошибка стадии имеет успешный trace span

Любой штатно возвращённый результат получает ActivityStatusCode.Ok, включая BusinessRejected. Repro подтвердил `Business rejection span status: Ok`.

**Исправление:** mapping IsSuccess/ErrorCode/Retryable в span status/attributes; отдельно обработать ожидание подтверждения. Источник: [StageExecutor.cs:43](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L43).

## AI Agent, stores и testing

### F14 · P1 · R — policy получает неверный признак mutation

POST tool с unset IsMutating имеет `IsEffectivelyMutating=true`, но policy получает `IsMutating ?? false`. Read-only policy разрешает запись. Native result/lifecycle дополнительно сообщает false. Repro: inferred-mutating=True, policy-mutating=False, executed=1.

**Исправление:** единое effective значение в policy, approvals, critic, result и lifecycle; проверять нормализованные параметры. Источник: [AgentToolHandler.cs:53,190](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentToolHandler.cs).

### F15 · P1 · R — tool references ломаются после stage JSON transport

Resolver обрабатывает CLR string, но после обычного stage-input round-trip параметры становятся JsonElement. `{{ref:prev.id}}` остаётся буквальной строкой вместо resolved-id. Прямой тест handler проходит и скрывает проблему реального execution path.

**Исправление:** нормализовать JSON scalars и рекурсивные containers до resolution/validation. Проверять serialize→deserialize→execute, включая nested refs. Источники: [AgentToolHandler.cs:544](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentToolHandler.cs#L544), [StageExecutor.cs:199](../../src/Pipelogiq.Sdk.Core/Execution/StageExecutor.cs#L199).

### F16 · P1 · S — Telegram approval не связан с chat/user владельца

Любой разрешённый чат может отправить `/approve <stageId>` или `/reject` для чужой ожидающей стадии **того же application**. Adapter использует общий API key без проверки связи stage с chat/user; server знает только application. Allowlist разрешает чат в целом и не решает ownership.

**Исправление:** проверять binding ожидающего approval к reply target и допустимому approver; использовать подписанный/непредсказуемый approval token с проверкой владельца и replay. Отсутствующий binding должен запрещать решение.

Источники: [TelegramAgentChannelHostedService.cs:273,343](../../src/Pipelogiq.Sdk.Agent/Agent/Telegram/TelegramAgentChannelHostedService.cs), [server resume:790](../../../pipelogiq/apps/go/internal/api/external.go#L790).

### F17 · P1 · R — critic feedback не включается в следующий prompt

Critic пишет историю типа critic_feedback, которую planner message builder игнорирует. Repro history с замечанием превратилась в единственный user message. Агент не получает причину отказа, а после лимита rejection применяется существующий fail-open. Сброс счётчика дополнительно нарушен удалением context key — F06.

**Исправление:** передавать feedback вместе с отвергнутым proposal и тестировать полный reject→rethink prompt. Источники: [AgentCriticHandler.cs:191](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentCriticHandler.cs#L191), [ClaudeLlmPlanner.cs:762](../../src/Pipelogiq.Sdk.Agent/Agent/Services/ClaudeLlmPlanner.cs#L762).

### F18 · P1 · S — rejection flow рассчитан на повтор handler, которого server не делает

ConfirmationHandler содержит post-resume ветку, но server сразу устанавливает Completed/Failed и `agent:approved`; handler не исполняется повторно. После reject следующий ReAct think не имеет RunNextIfFailed и блокируется server dependency condition. В plan-and-execute перед responder остаются невыполненные mutations. Вывод основан на полном чтении переходов; live end-to-end подтверждение требуется.

**Исправление:** согласовать rejection state machine: отменить/пропустить неподтверждённые mutations и запустить отказ/повторное планирование либо responder. Не опираться на ветку handler, недостижимую при штатном resume через текущий server API.

Источники: [AgentConfirmationHandler.cs:23](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentConfirmationHandler.cs#L23), [AgentThinkHandler.cs:437](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentThinkHandler.cs#L437), [server resume:352](../../../pipelogiq/apps/go/internal/store/stage_append_resume.go#L352), [server dispatch condition:775](../../../pipelogiq/apps/go/internal/store/store.go#L775).

### F19 · P2 · R — из одобренного списка выполняется только первая mutation

Think извлекает одну одобренную mutation и сразу добавляет responder вместо продолжения списка. Repro: из двух операций одна осталась в ApprovedMutations, дальнейшего think нет.

**Исправление:** выполнить ровно одобренный список в порядке, затем responder; не открывать новое произвольное планирование mutations. Источник: [AgentThinkHandler.cs:127,357](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentThinkHandler.cs).

### F20 · P2 · S — сочетание critic и human confirmation обходит review

Forced confirmation делает return до critic routing; approved mutation тоже идёт сразу к tool. При CriticOnMutating + RequireConfirmationForMutations часть операций не попадает к critic. Critic input также не включает список MutationsToConfirm.

**Исправление:** единый proposal и явный порядок critic→approval→approved execution. Источники: [AgentThinkHandler.cs:240](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentThinkHandler.cs#L240), [AgentCriticBase.cs:83](../../src/Pipelogiq.Sdk.Agent/Agent/Services/AgentCriticBase.cs#L83).

### F21 · P2 · S — plan-and-execute меняет порядок зависимых calls

Все reads группируются перед writes, даже без confirmation. План createItem→getItem(ref:create.id) превращается в getItem→createItem и ломает зависимость.

**Исправление:** сохранять порядок или явный DAG; approval вставлять перед конкретной mutation-группой. Источник: [AgentOrchestratorHandler.cs:112,142](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentOrchestratorHandler.cs).

### F22 · P2 · R — retry 429 теряет attachments и тратит think budget

Step counter увеличивается до LLM call, attachments передаются только при stepCount=1. Repro: первая попытка получила вложение, retry — нет; think-count=2. Серия rate limits может исчерпать MaxThinkSteps без единого завершённого решения. История содержит текст, поэтому замечание в коде о сохранении attachments в истории тоже неверно.

**Исправление:** различать transport attempts и logical decisions; хранить attachments у сообщения до успешной обработки, проверять последующие reasoning calls. Источник: [AgentThinkHandler.cs:41,173,199,215](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentThinkHandler.cs).

### F23 · P2 · R+S — OpenAPI importer пропускает распространённые формы

Repro валидного OpenAPI path-level `id` показал отсутствие параметра. По исходникам: ParseSwagger2Body пуст; Swagger2 primitive query type ищется в schema вместо самого parameter; required из allOf не объединяются. Отдельное документированное ограничение, не ошибка: поддерживаются JSON specs, YAML не поддерживается.

**Исправление:** fixtures OpenAPI3/Swagger2, merge path+operation params, рабочий Swagger2 body и allOf; до исправления явно ограничить документированную совместимость. Источник: [OpenApiToolLoader.cs:146,184,225,244](../../src/Pipelogiq.Sdk.Agent/Agent/OpenApi/OpenApiToolLoader.cs).

### F24 · P2 · S — per-session budget фактически является soft per-run guard

Счётчики хранятся в pipeline context, session store сохраняет историю без spending ledger. Новый pipeline той же session начинает счётчики заново. Gate стоит перед think, не перед всеми plan/synthesize/critic calls; post-call usage не обеспечивает hard cap.

**Исправление:** переименовать обещание в per-run soft budget либо реализовать persistent session accounting и gates для всех модельных вызовов. Источники: [AgentUsageContextHelper.cs:17](../../src/Pipelogiq.Sdk.Agent/Agent/Services/AgentUsageContextHelper.cs#L17), [AgentThinkHandler.cs:173](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentThinkHandler.cs#L173), [AgentResponderHandler.cs:104](../../src/Pipelogiq.Sdk.Agent/Agent/Handlers/AgentResponderHandler.cs#L104).

### F25 · P2 · S — testing harness не воспроизводит production state machine

Harness напрямую вызывает mock planner/tools, минуя реальные Think/Orchestrator/Critic/Responder; NeedConfirmation просто продолжает цикл. ToolCallsExecuted включает denied/missing tool, IsSuccess выставляется true при отсутствии исключения. Поэтому проходящий сценарий не доказывает approvals, leases или production loop.

**Исправление:** исполнять реальные handlers через fake scheduler и serialized boundaries; либо честно назвать существующий инструмент scripted tool harness и ограничить обещания. Добавить независимые end-to-end contract tests. Источник: [AgentTestHarness.cs:91,146,183,213](../../src/Pipelogiq.Sdk.Testing/AgentTestHarness.cs).

### F26 · P2 · S — объявленные lifecycle events не испускаются

OnApprovalRequestedAsync и OnBudgetWarningAsync присутствуют в interfaces/composite/metrics, но handlers их не вызывают. Соответствующие metrics остаются нулевыми. Tool/session events подключены.

**Исправление:** связать события с фактическими переходами, точно определить once/per-attempt семантику или убрать неработающие обещания. Источники: [IAgentLifecycleObserver](../../src/Pipelogiq.Sdk.Agent/Agent/Services/IAgentLifecycleObserver.cs), [MetricsLifecycleObserver](../../src/Pipelogiq.Sdk.Agent/Agent/Services/MetricsLifecycleObserver.cs).

### F27 · P2 · S — Redis registration не определяет ownership и игнорирует connectionString

Extensions сами создают multiplexer и регистрируют готовый singleton instance, не обеспечивая disposal собственной зависимости. Если multiplexer уже зарегистрирован, UseRedisMemoryStore(connectionString) может молча использовать его вместо переданной строки.

**Исправление:** container-owned factory registration; явный overload для externally owned connection; отдельные именованные backend configs или ошибка конфликта вместо игнорирования строки. Источник: [RedisAgentStoreExtensions.cs:29,63,84](../../src/Pipelogiq.Sdk.Redis/RedisAgentStoreExtensions.cs).

## Examples, выпуск и зависимости

### F32 · P2 · R — examples и CI pack не проходят полную проверку

MinimalWorker не компилируется: typed IStageHandler<T> не наследует no-input IStageHandler, а instance overload RegisterHandler принимает только последний. WorkerAndPipelineHost использует Agent API без reference на Agent. Эти проекты отсутствуют в solution, поэтому обычная сборка не ловит ошибки. Общий pack, используемый CI, падает на SmartExpenseAgent, HttpWorker, ProductionWorker: examples наследуют PackageReadmeFile и пытаются паковаться без включённого README.

**Исправление:** typed registration descriptor/overloads, references, компиляция всех examples в CI; установить IsPackable=false для examples/tests или паковать явно только семь библиотек. Сохранить smoke tests, использующие публичный SDK API.

Источники: [MinimalWorker:39](../../examples/MinimalWorker/Program.cs#L39), [WorkerAndPipelineHost.csproj](../../examples/WorkerAndPipelineHost/Pipelogiq.Sdk.Examples.WorkerAndPipelineHost.csproj), [CI](../../.github/workflows/ci.yml), [Directory.Build.props](../../Directory.Build.props).

### F33 · P2 · R — ProductionWorker использует уязвимую telemetry dependency

NuGet vulnerability scan выявил transitive OpenTelemetry.Api **1.9.0** в ProductionWorker. Advisory **GHSA-g94r-2vxg-569j / CVE-2026-40894**, severity Moderate, касается чрезмерного выделения памяти при parsing propagation headers. Исправленная версия Api — **1.15.3**. Наличие пакета подтверждено; эксплуатация конкретным примером не проверялась. В семи библиотеках этот scan известных уязвимых packages не нашёл.

**Исправление:** согласованно обновить семейство OpenTelemetry в примере до совместимых исправленных версий и добавить dependency scan в CI. Источники: [ProductionWorker.csproj](../../examples/ProductionWorker/ProductionWorker.csproj), [advisory разработчика](https://github.com/open-telemetry/opentelemetry-dotnet/security/advisories/GHSA-g94r-2vxg-569j).

## Keywords/context и связанные ошибки платформы

Рекомендация и полный migration plan: [Keywords и context](../keywords-and-context.md). Существующий AddKeyword имеет реальные потребители, поэтому механический alias на AddContextItem не сохраняет поведение. Рекомендуется оставить роль labels и убрать неясное название Keyword; альтернативное объединение в context потребует explicit metadata role и платформенной миграции. Ни одно изменение API ещё не выполнено.

### K01 · P2 · R+S — ключи и значения keywords трактуются по-разному

UI отображает value, policy engine сопоставляет value, pipeline filter `keywords` ищет key. На pair workflow/payment фильтр payment не находит pipeline, workflow находит. Проверена эквивалентная SQL selection в memory SQLite, без производственной БД. В текущем UI tags picker не подключён; это несогласованный контракт, а не заявление о проверенном click-сценарии.

**Исправление:** единый key/value selector для labels и совместимость legacy value-only policies. Источники: [filter:159](../../../pipelogiq/apps/go/internal/store/pipeline_ext.go#L159), [UI:167](../../../pipelogiq/apps/web/src/hooks/use-pipelines.ts#L167), [policies:420](../../../pipelogiq/apps/go/internal/store/policy_runtime.go#L420).

### K02 · P2 · S — JSON string context environment не совпадает с policy environment

SDK AddContextItem("environment", "prod") сериализует значение как JSON string с кавычками. Server policy loader делает LOWER(pci.value), получая `"prod"`, а matcher сравнивает с `prod`. Поэтому environment-specific policy может не примениться. Это boundary issue SDK/server, а не основание объявлять произвольный context универсальными tags.

**Исправление:** единый decoder context scalar на сервере с legacy fallback; тест SDK-generated context→runtime policy. Источники: [BaseBuilder.cs:169](../../src/Pipelogiq.Sdk.Core/Builders/BaseBuilder.cs#L169), [policy loader:402](../../../pipelogiq/apps/go/internal/store/policy_runtime.go#L402), [matcher:629](../../../pipelogiq/apps/go/internal/store/policy_runtime.go#L629).

### K03 · P2 · S — structured context search фильтрует только текущую страницу

UI разбирает `orderId:123` в contextFilters, убирает его из серверного search, затем фильтрует data.items. Совпадение на следующей странице не будет найдено, total/pagination остаются от общего запроса. Глобальный свободный текстовый поиск сервера при этом действительно ищет context по всей выборке и исключает sensitive values.

**Исправление:** серверные structured filters до LIMIT/OFFSET и count; после этого исправить UI. Источники: [search parser:107](../../../pipelogiq/apps/web/src/components/pipelines/PipelineSearchBar.tsx#L107), [page filter:139](../../../pipelogiq/apps/web/src/pages/Pipelines.tsx#L139), [server search:100](../../../pipelogiq/apps/go/internal/store/pipeline_ext.go#L100).

## Что убрать, упростить или явно ограничить

| Элемент | Рекомендация |
|---|---|
| Static ItemsByPipeline + locks | Удалить при F04: неработающее второе хранилище context |
| GlobalRunnerContext auth | Удалить из execution/request paths; implicit configuration объявить deprecated, если нужна совместимость |
| Shared BaseBuilder capabilities | Разделить авторизацию, labels, context; LogBuilder не должен иметь молча неработающие методы |
| Keyword / AddKeyword | Предпочтительно переименовать в Labels/AddLabel с deprecation; wire migration отдельно. WithKeyword в текущем SDK нет |
| Object-based общие request/response DTO | Разделить по операциям; внешний API может остаться удобным, wire mapper должен быть строгим |
| PipelineContext.ValueType с CLR assembly names | Для Java спроектировать portable schema/type mapping; до этого сохранять legacy reading и idempotency semantics |
| Public mutable PipelineLogger.Logs | Заменить управляемым API и read-only snapshot |
| QueueProvisioningMode.Ensure | Исправить согласно topology сервера либо deprecate; не оставлять ложное DLQ provisioning |
| Мёртвые confirmation post-resume ветки | Убрать после согласования state machine и regression tests |
| Пустой ParseSwagger2Body | Реализовать или убрать обещание поддержки; пустой метод не считать поддержкой Swagger2 body |
| Unused AgentOrchestrator apiClient; AppendStagesAsync helper | Убрать dependency; переименовать helper, который только строит стадии, после проверки публичной совместимости |
| AgentTestHarness duplicate map/local, обещания full ReAct/autoapprove | Упростить implementation и честно ограничить контракт либо заменить реальным handler harness |
| Неиспускаемые lifecycle events | Реализовать или убрать в объявленном breaking release |
| Legacy IAgentNotifier / routers / query-body APIs | Не удалять автоматически: сначала инвентаризация consumers, deprecated period и migration guide |

Мелкие P3: валидировать Duration **до** округления (`Every(9.5s)` сейчас превращается в 10, `Jitter(-0.1s)` в 0); проверять обязательный reason при rejection; ограничить размер диагностических HTTP response bodies в exceptions; определить ownership self-owned HttpClient. Socket exhaustion из-за pooling не подтверждён и не заявляется.

## Что сохранить и задокументировать как ограничения

* At-least-once и кооперативная отмена не обеспечивают exactly-once внешних действий. Бизнес-idempotency и reconciliation остаются обязанностью интеграции.
* `Retryable=null/false/true` различаются; nullable bool/int options нельзя бездумно заменить default values.
* Tool failure внутри успешной pipeline stage — намеренная возможность дать агенту восстановиться. Не превращать все tool errors в terminal stage failure.
* Critic fail-open при ошибке/cap — явный текущий design choice, закреплён тестами. Документировать; желательно добавить fail-closed режим. Critic не заменяет authorization policy.
* Redis/Postgres session Save — whole-history last-write-wins. Защиты от параллельных сообщений одной session нет по контракту; нужны session serialization/CAS, если она требуется.
* TTL обновляется на save, не read. Redis memory TTL действует на весь список; PostgreSQL фильтрует expired rows без cleanup job. Нужен предел/cleanup при длительной эксплуатации.
* InMemory session store возвращает mutable list по ссылке; defensive copies улучшат согласованность с Redis/PG. Store keys не получают application/tenant namespace автоматически — session IDs должны быть достаточно scoped.
* Agent memory keyword scoring не связан с Pipeline KeywordDto: его не удалять при очистке AddKeyword. Это substring relevance, не semantic RAG; Redis и PG рассматривают разный объём кандидатов.
* OpenAI document attachments, raw audio и Ollama critic имеют ограничения. Проверять матрицу provider capabilities; не обещать одинаковые возможности для всех провайдеров.
* `docs/rag.md` — будущий дизайн, не реализованный пакет. Исправить misleading комментарии об очистке completed session и наследовании sealed Postgres store.
* Schedule cron/catchup/overlap исполняются сервером. Queue не формирует строгую цепочку backlog; Catchup.None всё ещё запускает последний пропущенный tick. Это действующая семантика, а не ошибка porting.
* Idempotency hash сохраняет ValueType и текст вложенных JSON-строк. Переход .NET→Java или keywords→context не должен незаметно менять идентичность того же запроса.

Источники для stores/limits: [IAgentSessionStore](../../src/Pipelogiq.Sdk.Agent/Agent/Services/IAgentSessionStore.cs), [Redis sessions](../../src/Pipelogiq.Sdk.Redis/RedisAgentSessionStore.cs), [Postgres sessions](../../src/Pipelogiq.Sdk.Postgres/PostgresAgentSessionStore.cs), [Postgres memory](../../src/Pipelogiq.Sdk.Postgres/PostgresAgentMemoryStore.cs), [schedule semantics](../../src/Pipelogiq.Sdk.Core/Contracts/ScheduleContracts.cs), [idempotency hash](../../../pipelogiq/apps/go/internal/store/pipeline_idempotency.go#L151).

## Отдельные интеграционные риски I

1. AMQP publish без mandatory/BasicReturn: удаление result queue между проверкой и публикацией может дать confirm unroutable message и последующий ACK input. Нужен реальный broker test.
2. Server-side consumer cancellation без connection loss: удалить/создать handler queue и убедиться, что subscription registry обновляется и worker повторно подписывается.
3. Renewal прекращается перед result reporting; server fencing проверяет expiry при **применении** результата. Медленный report/broker backlog может отбросить уже accepted result. Нужен согласованный execution/result delivery contract.
4. Readiness при отсутствии всех handler queues: текущее ready не гарантирует способность обработать задания. Уточнить expected health policy.
5. Schedule raw definition/redaction из F02 и rejection state machine F18 требуют server-backed тестов прежде, чем объявить исправление завершённым.

## Порядок исправлений и критерии готовности

1. **Контрактный фундамент:** F01–F03, узкие DTO, стабильные definitions, auth isolation. Golden JSON от .NET прогоняется через реальные Go request structs/handlers; обычное/idempotent создание и повторный schedule apply реально проходят.
2. **Execution correctness:** F04–F13, context patches/sensitivity, DI/input validation, AMQP DLQ, HTTP leases/dispositions и bounded lifecycle. Проверки потери соединения, дубликатов, параллельных стадий, долгого handler и transient report failure.
3. **Agent correctness:** F14–F27, real serialized tools, policy enforcement, ownership approvals, reject/critic transitions, approvals batch, retries/attachments и ограниченный честный testing API.
4. **Публичный API и metadata:** согласовать Labels либо context-role; исправить K01–K03 и F28–F31; написать migration/deprecation guide и обновить consumers. Для объединения keywords с context нужен отдельный server/DB план.
5. **Release gate:** F32–F33, все examples компилируются, pack семи библиотек успешен, dependency scan, интеграционные tests AMQP/HTTP/Redis/Postgres, точная документация ограничений.
6. **Java:** переносить исправленный и зафиксированный контракт; проверять .NET→Java, Java→.NET, mixed pipeline, shared stores и одинаковые idempotency requests. Не переносить найденные ошибки ради буквального соответствия.

Нужные tests проверяют границы и наблюдаемое поведение: настоящий wire вместо одного DTO, результат после server persistence вместо локального dictionary, production handlers вместо имитирующего их mock loop. Проходящие 108 текущих tests полезны, но этих гарантий пока не дают.
