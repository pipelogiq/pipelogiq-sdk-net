# Verification

The SDK solution includes all seven libraries, all six examples and three test projects. Unit tests need .NET 8. Runtime and store integration tests are explicitly skipped when their required environment is absent; a skip is not counted as integration coverage.

## Complete disposable run

Install Docker, Go, Python 3 and .NET SDK/runtime 8, and check out the matching server branch next to this repository:

```sh
DOTNET=/path/to/dotnet python3 scripts/verify-integration.py --server ../pipelogiq --repeat 3
```

The script creates uniquely named PostgreSQL, RabbitMQ and Redis containers on dynamic loopback ports. It builds the current server `infra/docker/Dockerfile.migrate` into a uniquely tagged local image and migrates a fresh database twice. It then builds and starts the actual Go API/scheduler, runs the complete SDK suite three times in Debug and three times in Release, replays exported .NET request fixtures against Go DTOs with the race detector, audits dependencies and compiles/runs an independent consumer from locally packed NuGet packages with a fresh package cache. It removes only its own processes, containers, network and migration image, including after a failure. Logs and TRX stay in `artifacts/sdk-verify-*/`.

Set `LIQUIBASE_IMAGE` to reuse an independently verified migration image from the same server Dockerfile. The script resolves it to an immutable image ID, records that ID in `migration-image.json`, and never removes an override image. Existing containers and databases are never reused. `--repeat 1` runs each SDK configuration once; the Go race suite still runs twice.

No Telegram, LLM or business-system credentials are required. Provider/approval tests use deterministic fixtures. This does not validate a live provider account or claim exactly-once business side effects.

## Persistent package-consuming SDK Lab

The sibling `../pipelogiq-sdk-lab` project keeps a source-built server, dashboard, PostgreSQL, RabbitMQ and Redis available for inspection. Its scenario app and independent test projects consume all seven SDK packages from `artifacts/local-feed`, with no production project references. The guard compares the feed, NuGet cache, extracted assemblies and consumer output byte for byte. Nothing is published to nuget.org.

From that project, run `python3 scripts/lab.py pack`, `up`, `run --scenario all`, and `verify --repeat 3`. `vesselops --repeat 3` verifies the real neighboring VesselOps API/worker against the same packages and isolated business data. `restart-server` reapplies migrations and rebuilds the server while preserving data; `down` removes the lab's own resources. See its README and feature matrix for prerequisites, reports, live event/approval/schedule cases, and explicit external-provider limitations.

## Focused checks

```sh
python3 scripts/check-repository.py
python3 scripts/check-secrets.py
python3 scripts/check-release.py --tag v0.5.0
python3 -m unittest discover -s scripts/tests -p 'test_*.py'
dotnet build PipelogiqSdk.sln -c Release
dotnet test PipelogiqSdk.sln -c Release
bash scripts/verify-packages.sh
PUSH_PACKAGES=false bash scripts/publish-nuget.sh
dotnet list PipelogiqSdk.sln package --vulnerable --include-transitive --format json > artifacts/vulnerabilities.json
python3 scripts/check-vulnerabilities.py artifacts/vulnerabilities.json
```

The package guard checks stable .NET 8 selection in `global.json`, reads `Directory.Build.props`, checks the dated changelog and release notes, and rejects mismatched tags. It validates all seven NuGet packages and symbol packages, including their internal SDK dependency versions and packaged README/release notes metadata. The independent consumer also checks assembly, file and informational versions. The publish script defaults to a local pack-only run and rejects output directories containing stale packages. See [release steps](../RELEASE.md) for the protected manual publishing workflow, artifact provenance checks and external account prerequisites.

Optional integration configuration (use disposable services):

| Variable | Enables |
|---|---|
| `PIPELOGIQ_TEST_RABBITMQ_URL` | Actual broker topology, TTL, publisher confirms/returns, recovery, cancellation, leases and drain tests |
| `PIPELOGIQ_TEST_REDIS` | Redis TTL, namespaces, ownership, serialization and cancellation |
| `PIPELOGIQ_TEST_POSTGRES` | Npgsql connection string for agent store tests |
| `PIPELOGIQ_TEST_API_URL`, `PIPELOGIQ_TEST_API_KEY` | Full .NET→Go server→PostgreSQL/RabbitMQ pipelines and schedules |
| `PIPELOGIQ_TEST_DATABASE_URL` | PostgreSQL URL for Go filter/pagination tests |
| `PIPELOGIQ_SDK_CONTRACT_FIXTURE` | Writes .NET request fixtures; the Go API contract test reads the same file |

CI runs both configurations, all examples, repeated unit/broker/store integration tests, dependency audit and packaged-consumer verification. Cross-repository server integration uses the script above so that both unmerged working trees can be verified together. The web changes are separately checked with `npm test` and `npm run build` in the server's `apps/web`; backend checks include `go test -race ./... -count=2` and `go vet ./...`.
