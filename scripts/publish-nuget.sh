#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET_CMD="${DOTNET:-dotnet}"
NUGET_SOURCE="${NUGET_SOURCE:-https://api.nuget.org/v3/index.json}"
PUSH_PACKAGES="${PUSH_PACKAGES:-false}"
VERSION="$(python3 "$ROOT_DIR/scripts/check-release.py" --print-version)"

if [[ "$PUSH_PACKAGES" != "true" && "$PUSH_PACKAGES" != "false" ]]; then
  echo "PUSH_PACKAGES must be true or false." >&2
  exit 1
fi

if [[ "$PUSH_PACKAGES" == "true" ]]; then
  if [[ -z "${NUGET_API_KEY:-}" ]]; then
    echo "NUGET_API_KEY is required." >&2
    exit 1
  fi
  tag_commit="$(git -C "$ROOT_DIR" rev-parse --verify "refs/tags/v$VERSION^{commit}" 2>/dev/null || true)"
  if [[ "$tag_commit" != "$(git -C "$ROOT_DIR" rev-parse HEAD)" || -n "$(git -C "$ROOT_DIR" status --porcelain)" ]]; then
    echo "Publishing requires a clean checkout at tag v$VERSION." >&2
    exit 1
  fi
fi

# Isolate each run so old or unrelated artifacts can never be pushed.
if [[ -z "${OUTPUT_DIR:-}" ]]; then
  mkdir -p "$ROOT_DIR/artifacts/releases/$VERSION"
  OUTPUT_DIR="$(mktemp -d "$ROOT_DIR/artifacts/releases/$VERSION/run.XXXXXX")"
fi
mkdir -p "$OUTPUT_DIR"
shopt -s nullglob
existing_packages=("$OUTPUT_DIR"/*.nupkg "$OUTPUT_DIR"/*.snupkg)
if (( ${#existing_packages[@]} > 0 )); then
  echo "OUTPUT_DIR already contains packages; choose an empty directory." >&2
  exit 1
fi

# Pack and publish in dependency order.
projects=(
  "$ROOT_DIR/src/Pipelogiq.Sdk.Core/PipelogiqSDK.Core.csproj"
  "$ROOT_DIR/src/Pipelogiq.Sdk/PipelogiqSDK.csproj"
  "$ROOT_DIR/src/Pipelogiq.Sdk.Http/PipelogiqSDK.Http.csproj"
  "$ROOT_DIR/src/Pipelogiq.Sdk.Agent/PipelogiqSDK.Agent.csproj"
  "$ROOT_DIR/src/Pipelogiq.Sdk.Redis/Pipelogiq.Sdk.Redis.csproj"
  "$ROOT_DIR/src/Pipelogiq.Sdk.Postgres/Pipelogiq.Sdk.Postgres.csproj"
  "$ROOT_DIR/src/Pipelogiq.Sdk.Testing/Pipelogiq.Sdk.Testing.csproj"
)
packages=(PipelogiqSDK.Core PipelogiqSDK PipelogiqSDK.Http PipelogiqSDK.Agent PipelogiqSDK.Redis PipelogiqSDK.Postgres PipelogiqSDK.Testing)

"$DOTNET_CMD" restore "$ROOT_DIR/PipelogiqSdk.sln" --disable-build-servers
for project in "${projects[@]}"; do
  "$DOTNET_CMD" pack "$project" -c Release -o "$OUTPUT_DIR" --no-restore --disable-build-servers
done
python3 "$ROOT_DIR/scripts/check-release.py" --packages "$OUTPUT_DIR"

if [[ "$PUSH_PACKAGES" != "true" ]]; then
  echo "Verified packages built in $OUTPUT_DIR; no packages published."
  exit 0
fi

for package in "${packages[@]}"; do
  "$DOTNET_CMD" nuget push "$OUTPUT_DIR/$package.$VERSION.nupkg" \
    --source "$NUGET_SOURCE" --api-key "$NUGET_API_KEY" --skip-duplicate --no-symbols
done
for package in "${packages[@]}"; do
  "$DOTNET_CMD" nuget push "$OUTPUT_DIR/$package.$VERSION.snupkg" \
    --source "$NUGET_SOURCE" --api-key "$NUGET_API_KEY" --skip-duplicate
done
