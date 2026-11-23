# Releasing .NET SDK 0.5.1

The .NET SDK uses stable version `0.5.1` and remains compatible with Pipelogiq server `0.5.0` and its migrations. This patch does not require a Java SDK release. All seven NuGet packages inherit `VersionPrefix` from `Directory.Build.props`; they have no prerelease suffix. This checkout prepares the release. It does not establish that GitHub or NuGet account settings have been configured or that anything has been published.

## Local preparation

Use the .NET 8 SDK/runtime selected by `global.json` and Python 3:

```bash
python3 scripts/check-repository.py
python3 scripts/check-secrets.py
python3 scripts/check-release.py --tag v0.5.1
python3 -m unittest discover -s scripts/tests -p 'test_*.py'
DOTNET=/path/to/dotnet bash scripts/verify-packages.sh
PUSH_PACKAGES=false DOTNET=/path/to/dotnet ./scripts/publish-nuget.sh
```

The packaged consumer uses a fresh NuGet cache. Both packing paths validate seven `.nupkg` and seven `.snupkg` files, their IDs/versions, internal SDK dependency versions, README and release-notes metadata. The local publishing script defaults to packing only, rejects a supplied output directory containing old packages, and creates an isolated directory under `artifacts/releases/0.5.1/`.

Before a release tag is created, review and commit the intended source changes, merge them into `main`, and obtain a green CI run. Do not discard unrelated local work to make the tree clean. `v0.5.1` must identify the reviewed commit on `main`; the release workflow rejects a dirty checkout, a mismatched tag or a commit outside `origin/main` history. A future release requires updating the version, current compatibility/install docs, changelog, release notes and the workflow's explicit tag choice together.

## Release workflow

`.github/workflows/release.yml` has these stages:

1. Validate the exact `v0.5.1` tag, clean checkout and ancestry in `main`.
2. Run the complete reusable CI against that commit: both configurations, repeated unit/broker/store tests, repository/secret checks, vulnerability audit and independent packaged consumer.
3. Pack that same commit once, verify all fourteen package artifacts, and upload them with a manifest containing the commit, version and SHA-256 of every package.
4. Only on an explicitly requested manual publication from the canonical repository's `main` branch, enter the protected `nuget` environment. Before requesting a NuGet credential, query GitHub to verify required reviewers and prevention of self-review, then download the immutable workflow artifact and recheck its manifest and package contents. A missing, inaccessible, malformed or unprotected environment blocks publication. The publish command repeats this protection check before pushing packages.
5. Check package-ID eligibility, exchange GitHub OIDC for a short-lived NuGet credential, and publish only the fixed seven SDK package IDs and their symbols.

A tag push performs verification and packaging only. For a dry run, dispatch **Release NuGet** from `main`, select `v0.5.1`, and leave `publish` disabled. To publish later, enable `publish`; GitHub environment reviewers must approve the job. Publication never rebuilds packages after obtaining a credential. The workflow does not create a GitHub release automatically; after successful package publication, create it from the verified tag using [the prepared release notes](docs/releases/RELEASE_NOTES_v0.5.1.md).

On a retry, an existing NuGet version is accepted only when its archive contents match the verified local package, excluding NuGet's added repository signature. A different payload at the same version blocks publication. Symbol uploads use NuGet's duplicate handling. Prefer rerunning failed jobs so the same verified artifact is reused.

## One-time external setup

An authorized repository/package owner must configure these settings outside source control:

- Protect `main` and release tags, require CI, and prevent unreviewed direct changes to the workflows.
- Create the GitHub environment **`nuget`**, configure required reviewers, enable prevention of self-review, and restrict deployment branches to `main`. Both reviewer settings are mandatory; an environment without them fails the workflow's API check. The publishing job has `actions: read` permission to inspect protection settings. Manual release workflows must be dispatched from `main` even though they check out the release tag.
- Set the environment secret **`NUGET_USER`** to the actual NuGet profile username, not an email address. The account must own `PipelogiqSDK` or be an active member of its owning organization. Repository access alone does not grant NuGet ownership.
- In NuGet Trusted Publishing, configure the actual package owner, GitHub owner **`pipelogiq`**, repository **`pipelogiq-sdk-net`**, workflow filename **`release.yml`** (without its directory) and environment **`nuget`**. Scope the policy to this SDK package family (`PipelogiqSDK*`) and the required publishing actions.
- For ordinary releases, allow new versions of already-owned packages. For the first release only, enable new-package creation in the same scoped policy. No long-lived API key is stored in GitHub by this workflow.

The current official documentation supports separate policy scopes for new package IDs and new versions; the actual account's policy permissions still need to be configured and verified by its owner. See [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) and the official [NuGet login action](https://github.com/NuGet/login). The action is pinned to a reviewed commit in the workflow.

## First publication of the six new package IDs

`PipelogiqSDK` is the existing package. These are the only new IDs that the workflow can explicitly bootstrap:

- `PipelogiqSDK.Core`
- `PipelogiqSDK.Http`
- `PipelogiqSDK.Agent`
- `PipelogiqSDK.Redis`
- `PipelogiqSDK.Postgres`
- `PipelogiqSDK.Testing`

Confirm that the intended NuGet owner can create these IDs. Then dispatch the workflow from `main` with `publish` and `bootstrap_new_package_ids` enabled, review the exact tag/commit and artifact manifest, and approve the protected environment. Without that flag, a missing package ID blocks publication. The flag never permits creation of a missing `PipelogiqSDK` base package or an arbitrary ID. Remove new-package creation permission from the NuGet policy after a successful bootstrap.

GitHub environment settings, NuGet owner permissions and the OIDC policy are external prerequisites. Local tests do not demonstrate that these account settings exist, and source preparation does not publish or reserve package IDs.

## Versioning policy

`0.5.1` is stable; a suffix such as `-preview.N` denotes a prerelease. On the `0.x` line, minor releases may contain documented breaking changes. Patch releases should remain backwards compatible where practical. From `1.0.0`, breaking changes require a major version. Keep historical release notes and dated verification artifacts unchanged.
