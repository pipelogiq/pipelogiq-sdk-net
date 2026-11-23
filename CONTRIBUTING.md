# Contributing

Thanks for helping improve the Pipelogiq .NET SDK.

## Prerequisites

- .NET SDK/runtime 8.0; `global.json` selects the latest installed .NET 8 feature band.
- Python 3 for release/hygiene checks.
- Docker and Go for the optional disposable cross-repository integration run.

## Build

```bash
dotnet restore
dotnet build PipelogiqSdk.sln
```

## Tests

```bash
dotnet test PipelogiqSdk.sln
```

The solution contains three test projects, seven libraries and six examples. Broker/store/server tests skip explicitly when their environment is missing; report those skips separately. Use [verification](docs/verification.md) for a disposable complete run.

```bash
python3 scripts/check-repository.py
python3 scripts/check-release.py --tag v0.5.1
python3 -m unittest discover -s scripts/tests -p 'test_*.py'
bash scripts/verify-packages.sh
```

Run builds serially in a checkout. To enable the staged-content hygiene/secret hook locally, run `git config core.hooksPath .githooks`; see [repository instructions](AGENTS.md). CI repeats these checks.

## Coding style

- Follow `.editorconfig` settings.
- Keep nullable reference types enabled.
- Prefer explicit, small changes.
- Do not mix behavioral refactors with formatting-only edits.

## Branch naming

Use one of:

- `feature/<short-description>`
- `fix/<short-description>`
- `chore/<short-description>`
- `docs/<short-description>`

## Pull request guidelines

- Keep PRs focused and reviewable.
- Include a clear problem statement and change summary.
- Link related issues (if any).
- Update docs/examples when API usage changes.
- Ensure the relevant tests, package verification and source hygiene checks pass before requesting review.
- Keep active public documentation in English. Historical audit records remain unchanged and are linked through [their English summary](docs/audits/README.md).
- Release preparation and external publication are separate actions; follow [RELEASE.md](RELEASE.md).

## Source and credential checks

Enable the repository pre-commit hook and run the [source hygiene checks](docs/source-hygiene.md) before committing. CI repeats these checks.
