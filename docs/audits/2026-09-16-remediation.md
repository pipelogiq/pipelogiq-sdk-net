# Результаты исправлений после аудита .NET SDK

Исходный baseline: SDK `6f2dec9`, сервер `69b3a1f`. Изменения выполнены в рабочих ветках `fix/sdk-audit-hardening` обоих репозиториев. Пакеты не опубликованы. Исторические выводы сохранены в [первичном аудите](2026-09-16-dotnet-sdk-audit.md).

## Закрытие найденных проблем

| ID | Исправление и проверка |
|---|---|
| F01 | Узкие request DTO, mapping и сериализация; 26 реальных .NET payloads проверяются Go DTO. Live idempotent create и schedule upsert проходят. |
| F02 | Business-only schedule definition без credentials/trace; migration старых записей; безопасные GET→PUT и separate raw execution definition. Проверены разные traces, duplicate stage names, placeholders и live manual trigger с secret. |
| F03 | Авторизация на каждом запросе, изоляция клиентов, подавление чужих HttpClient default headers; legacy ambient builder ограничен одной конфигурацией. |
| F04 | `AddItem` пишет в Payload; static storage удалён. Изменение доходит до следующей стадии в обоих live transports. |
| F05 | Explicit context/log results объединяются с executor patch; sensitivity сохраняется при замене и новом sensitive item. |
| F06 | Deep context delta и tombstones; серверное удаление; неизменённый snapshot не затирает параллельные обновления. История маскирования защищает старые IO/logs. |
| F07 | Scope на execution при регистрации типа; async disposal. Проверены уникальные instances и освобождение в реальном pipeline. |
| F08 | Некорректный typed JSON — terminal validation, handler не вызывается. |
| F09 | AMQP confirmed retry publication и безопасный requeue при недоступной retry queue. Реальный RabbitMQ: topology, TTL и потеря маршрута. |
| F10 | HTTP report использует обновляемый lease deadline; renewal действует во время reporting. |
| F11 | Appended input сериализуется строкой; постоянные 4xx не попадают в бесконечный retry. Live append проходит в HTTP и AMQP. |
| F12 | Intake/execution cancellation разделены, bounded drain и timeout, late result suppression; tested cooperative/uncooperative handlers. |
| F13 | Потокобезопасный logger со snapshot; concurrent logging regression. |
| F14 | Inferred mutation classification участвует в policy; POST не превращается в read-only из-за nullable flag. |
| F15 | JSON-serialized reference templates разрешаются; некорректные ссылки классифицируются явно. |
| F16 | Telegram approval связан с pipeline/stage, waiting status, handler, сохранёнными chat/user IDs. Проверены чужие, отсутствующие, дублированные и redacted identities. |
| F17 | Critic feedback участвует в следующем think prompt всех трёх providers. |
| F18 | Rejection завершает approval безопасным переходом; ReAct отвечает, plan пропускает оставшиеся tool stages. Проверены replay, rollback и уже запущенная continuation. |
| F19 | Подтверждённый список исполняется полностью; regression на несколько действий и responder. |
| F20 | Forced approval не обходит critic, reviewer видит весь proposal; fail-open/fail-closed задаётся явно. |
| F21 | Сохраняется порядок plan, чтения не переносятся перед зависимыми записями. |
| F22 | 429 retry сохраняет attachments и не расходует логический think step. |
| F23 | OpenAPI path parameters, Swagger2 body, primitive schemas, required/allOf/ref handling и циклические ссылки покрыты fixtures. |
| F24 | Честные soft per-run budgets; aliases старых имён; gates и accounting planning/think/critic/composition. Это не hard billing cap. |
| F25 | Harness исполняет production handlers + executor через serialization/patch; честные waiting/failure и явные approvals. |
| F26 | Lifecycle hooks approval/budget действительно вызываются; regressions проверяют события. |
| F27 | Redis connection ownership и explicit configuration исправлены; namespace, TTL, defensive copies и PostgreSQL cleanup/cancellation проверены на настоящих stores. |
| F28 | Schedule key/header, overloads stage options, omitted policies, Allow и безопасная Definition согласованы. |
| F29 | Общий bootstrap mapper, корректный shutdown Reason, long-poll timeout; HTTP/AMQP parity tests. |
| F30 | LogBuilder больше не молча отбрасывает context: capability-specific base и явная migration error. |
| F31 | Неуспешный result выставляет error span status. |
| F32 | Все шесть examples в solution; typed registration, Agent reference, непакуемые examples; CI и независимый packaged consumer. |
| F33 | ProductionWorker использует OpenTelemetry 1.15.3 / exporter 1.15.3-beta.1; vulnerability scan direct+transitive — 0. |
| K01 | Предпочтительный API Labels; tag values и key/value labels filters разделены, legacy keyword-key filter сохранён. Семантика policy value-only документирована. |
| K02 | JSON environment корректно декодируется для policies и UI; tests raw/quoted/case variants. |
| K03 | Context, owner и environment filters выполняются сервером до count/page; SQLite, настоящий PostgreSQL и frontend query serialization tests. |

Дополнительные границы аудита также проверены: mandatory returns, восстановление broker consumer, degraded readiness при отсутствующих очередях. Результат после задержки в очереди принимается по текущим execution ID/attempt; race с lease recovery проверен на PostgreSQL. HTTP result теперь проверяет подлинность, срок и приложение worker session. Добавлены строгая валидация filter objects и защита pagination от переполнения.

## Проверки

Финальный воспроизводимый запуск: `scripts/verify-integration.py --server ../pipelogiq --repeat 3`.

- **230 .NET tests на прогон:** 179 Core/API/builders/Agent/stores, 48 runtime (в том числе 13 с настоящим RabbitMQ), 3 сквозных теста с настоящим сервером и обоими transports.
- **3 Debug + 3 Release**, без failures и skips. Это 1 380 успешных выполнений тестов в финальной серии, не 1 380 разных тестов. Предварительная отдельная серия в другом свежем окружении также прошла шесть раз.
- Solution Debug/Release: семь библиотек и шесть examples; финальная сборка без compiler warnings/errors.
- Fresh PostgreSQL migrations + повторный no-op migration; отдельные PostgreSQL result/recovery races и filters/search/pagination.
- Go: `go test -race ./... -count=2`, включая generated .NET wire fixtures и PostgreSQL; дополнительно `go test -tags pro -race ./...` и `go vet ./...`.
- Web: 13 tests, production build и eslint. Vite сообщает advisory о размере общего JS chunk; это не ошибка сборки.
- Упаковка семи библиотек; README проверен в каждом nupkg; consumer собирается и запускается с новым cache исключительно из созданных SDK packages.
- NuGet audit direct/transitive: 0 известных vulnerabilities. Отсутствующий/неполный отчёт и недоступный audit feed считаются ошибкой проверки.
- Проверки самого verification tooling отклоняют отсутствующие TRX, missing suites, unexpected skips, пустые reports и stale package sets.

Логи финального запуска: `artifacts/sdk-verify-b382ded6054e/` (ignored build artifacts). Скрипт сохраняет TRX/logs, а собственные процессы, containers и network удаляет. [Повторить проверки](../verification.md).

## Границы результата

Исправлены все 36 групп первичного аудита. Это не утверждение об отсутствии любых будущих дефектов. At-least-once доставка, кооперативная отмена, concurrent same-key last-write-wins, soft run budgets и whole-session last-write-wins остаются явными контрактами. Живые LLM/Telegram accounts и платные API не вызывались; adapters проверены детерминированными fixtures. Java SDK в этой работе не реализуется.

Обязательный порядок обновления и изменения API: [руководство миграции](../hardening-migration.md). Обоснование отдельной классификации и отказа от названия keyword: [Labels и context](../keywords-and-context.md).
