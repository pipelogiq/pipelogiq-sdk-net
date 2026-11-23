#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet_cmd="${DOTNET:-dotnet}"
version="$(python3 scripts/check-release.py --print-version)"
mkdir -p "$PWD/artifacts/package-verification"
artifacts="$(mktemp -d "$PWD/artifacts/package-verification/run.XXXXXX")"
mkdir -p "$artifacts/packages"
"$dotnet_cmd" pack PipelogiqSdk.sln -c Release -o "$artifacts/packages" "$@"
consumer_dir="$(mktemp -d "${TMPDIR:-/tmp}/pipelogiq-package-consumer.XXXXXX")"
trap 'rm -rf "$consumer_dir"' EXIT
python3 scripts/check-release.py --packages "$artifacts/packages"
cat > "$consumer_dir/Consumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="PipelogiqSDK" Version="$version" />
    <PackageReference Include="PipelogiqSDK.Http" Version="$version" />
    <PackageReference Include="PipelogiqSDK.Agent" Version="$version" />
    <PackageReference Include="PipelogiqSDK.Testing" Version="$version" />
    <PackageReference Include="PipelogiqSDK.Redis" Version="$version" />
    <PackageReference Include="PipelogiqSDK.Postgres" Version="$version" />
  </ItemGroup>
</Project>
EOF
cat > "$consumer_dir/NuGet.Config" <<EOF
<configuration><packageSources><clear /><add key="local" value="$artifacts/packages" /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources><packageSourceMapping><packageSource key="local"><package pattern="PipelogiqSDK*" /></packageSource><packageSource key="nuget"><package pattern="*" /></packageSource></packageSourceMapping></configuration>
EOF
cat > "$consumer_dir/Program.cs" <<'EOF'
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Reflection;
using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Http.Api;
using PipelogiqSDK.Http.Runner;
var options = new PipelogiqRunnerOptions { ApiKey = "package-compilation-only", ApiUrl = "http://127.0.0.1:1", MaxConcurrency = 3 };
var pipeline = PipelineBuilder.Create("packaged", options).AddLabel("priority", "critical").AddContextItem("tenant", 42).WithAction("step", "Handler").Build();
if (pipeline.Labels?.Count != 1 || pipeline.Stages?.Count != 1) throw new Exception("Invalid packaged builder result");
using var provider = new ServiceCollection().AddLogging().AddPipelogiqHttpWorker(options).BuildServiceProvider();
_ = provider.GetRequiredService<HttpPipelineRunner>();
var releaseVersion = Environment.GetEnvironmentVariable("PIPELOGIQ_EXPECTED_SDK_VERSION") ?? throw new Exception("Missing expected release version");
var assemblies = Directory.GetFiles(AppContext.BaseDirectory, "Pipelogiq*.dll");
if (assemblies.Length != 7) throw new Exception($"Expected seven SDK assemblies, found {assemblies.Length}");
foreach (var assemblyPath in assemblies)
{
    var assemblyVersion = AssemblyName.GetAssemblyName(assemblyPath).Version?.ToString();
    var info = FileVersionInfo.GetVersionInfo(assemblyPath);
    if (assemblyVersion != releaseVersion + ".0" || info.FileVersion != releaseVersion + ".0" ||
        !(info.ProductVersion == releaseVersion || info.ProductVersion?.StartsWith(releaseVersion + "+", StringComparison.Ordinal) == true))
        throw new Exception($"Incorrect SDK assembly version: {Path.GetFileName(assemblyPath)}");
}
Console.WriteLine("Packaged consumer passed.");
EOF
# A fresh cache proves the packages came from this checkout rather than nuget.org.
PIPELOGIQ_EXPECTED_SDK_VERSION="$version" NUGET_PACKAGES="$consumer_dir/cache" "$dotnet_cmd" run --project "$consumer_dir/Consumer.csproj" -c Release
