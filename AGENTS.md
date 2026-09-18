# .NET SDK development

This repository targets .NET 8 and ships seven NuGet libraries at the version in `Directory.Build.props`. Use [CONTRIBUTING.md](CONTRIBUTING.md), [verification](docs/verification.md) and [release steps](RELEASE.md) as the maintained command references.

- `src/Pipelogiq.Sdk.Core`: transport-independent contracts, builders, API client and executor.
- `src/Pipelogiq.Sdk` and `src/Pipelogiq.Sdk.Http`: AMQP and HTTP worker runtimes.
- `src/Pipelogiq.Sdk.Agent`, `.Redis`, `.Postgres`, `.Testing`: optional agents, stores and testing support.
- `PipelogiqSdk.sln` includes all seven libraries, six examples and three test projects. Examples/tests are not NuGet packages.
- Use the .NET 8 SDK/runtime for verification. `DOTNET=/path/to/dotnet` selects an isolated installation in the verification scripts. Never run parallel builds against the same checkout's `bin`/`obj` directories.
- Follow `.editorconfig`, keep nullable checking enabled, and separate behavior changes from bulk formatting.
- Prefer explicit per-client options, `AddLabel`, type-based handler registration and cancellation-aware I/O. Keep compatibility aliases and historical release notes unless an explicitly versioned change removes them.
- Broker/store/server tests require their documented disposable environment. Report skipped integration tests separately; never present them as passed coverage. Use deterministic fixtures for paid LLM/Telegram services unless explicitly authorized otherwise.
- Run `python3 scripts/check-repository.py` for current source hygiene and `--staged` for the exact index. The hook is enabled with `git config core.hooksPath .githooks`; CI repeats hygiene and secret checks. Never log API keys, broker URLs, session tokens or payload secrets.
- Current public guides are English. Preserve dated audit evidence in its original language and link through the English audit index.
- Release metadata, package IDs and all internal dependency versions must agree. Run the release and packaged-consumer checks before proposing publication. Do not commit, tag, push or publish unless the user explicitly requests that action.
