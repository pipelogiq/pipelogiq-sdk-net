"""Regression checks for NuGet package READMEs, host prerequisites, and compatibility guidance."""
from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
PACKAGES = (
    ("Pipelogiq.Sdk", "PipelogiqSDK", True),
    ("Pipelogiq.Sdk.Http", "PipelogiqSDK.Http", True),
    ("Pipelogiq.Sdk.Agent", "PipelogiqSDK.Agent", True),
    ("Pipelogiq.Sdk.Core", "PipelogiqSDK.Core", False),
    ("Pipelogiq.Sdk.Redis", "PipelogiqSDK.Redis", False),
    ("Pipelogiq.Sdk.Postgres", "PipelogiqSDK.Postgres", False),
    ("Pipelogiq.Sdk.Testing", "PipelogiqSDK.Testing", False),
)


def code_blocks(text: str, lang: str) -> list[str]:
    return re.findall(rf"^```{re.escape(lang)}\s*\n(.*?)^```", text, re.M | re.S)


class PackageReadmeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        props = ET.parse(ROOT / "Directory.Build.props").getroot()
        cls.version = props.findtext("PropertyGroup/VersionPrefix")
        assert cls.version

    def test_package_readmes_use_absolute_links_and_match_version(self):
        for folder, pkg_id, uses_host in PACKAGES:
            readme = ROOT / "src" / folder / "README.md"
            text = readme.read_text()
            with self.subTest(package=pkg_id):
                refs = re.findall(r"dotnet add package ([\w.\-]+) --version ([\w.\-]+)", text)
                self.assertIn((pkg_id, self.version), refs)
                if uses_host:
                    self.assertIn(("Microsoft.Extensions.Hosting", "8.0.1"), refs)
                    csharp = code_blocks(text, "csharp")[0]
                    self.assertIn("using Microsoft.Extensions.DependencyInjection;", csharp)
                    self.assertIn("using Microsoft.Extensions.Hosting;", csharp)
                    self.assertIn("Host.CreateApplicationBuilder(args)", csharp)
                    self.assertIn("builder.Build()", csharp)
                else:
                    self.assertNotIn("Microsoft.Extensions.Hosting", dict(refs))
                links = re.findall(r"\[[^\]]+\]\(([^)]+)\)", text)
                self.assertTrue(links)
                for target in links:
                    self.assertTrue(
                        target.startswith("https://"),
                        f"{readme} must use absolute HTTPS links for NuGet.org, got {target!r}",
                    )
                self.assertIn("https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE", text)
                self.assertNotRegex(text, r"v0\.5\.0\+|or later 0\.5\.x")

    def test_agent_readme_includes_complete_host_and_configuration_import(self):
        csharp = code_blocks((ROOT / "src/Pipelogiq.Sdk.Agent/README.md").read_text(), "csharp")[0]
        for expected in (
            "using PipelogiqSDK.Agent.Configuration;",
            "using PipelogiqSDK.Agent.Extensions;",
            "builder.Services.AddPipelogiq(",
            "builder.Services.AddPipelogiqAgent(",
            "using var host = builder.Build();",
            "host.Services.GetRequiredService<PipelineRunner>()",
            "runner.RegisterAgentHandlers();",
        ):
            self.assertIn(expected, csharp)

    def test_sdk_packages_do_not_add_hosting_as_runtime_dependency(self):
        for folder, pkg_id, _ in PACKAGES:
            csproj = next((ROOT / "src" / folder).glob("*.csproj"))
            text = csproj.read_text()
            with self.subTest(package=pkg_id):
                self.assertNotIn('Include="Microsoft.Extensions.Hosting"', text)
                self.assertIn('Include="README.md" Pack="true" PackagePath="\\"', text)

    def test_getting_started_uses_one_http_handler_end_to_end(self):
        text = (ROOT / "docs/getting-started.md").read_text()
        worker = code_blocks(text, "csharp")[0]
        self.assertIn("AddPipelogiqHttpWorker(", worker)
        self.assertIn("GetRequiredService<HttpPipelineRunner>()", worker)
        self.assertIn('runner.RegisterHandler<GreetStageHandler>("GreetStageHandler")', worker)
        self.assertIn('"stageHandlerName":"GreetStageHandler"', text)
        self.assertIn('context.AddItem("lastGreeting"', worker)

    def test_root_readme_and_getting_started_document_hosting_and_private_amqp(self):
        for rel in ("README.md", "docs/getting-started.md"):
            text = (ROOT / rel).read_text()
            with self.subTest(doc=rel):
                self.assertIn("dotnet add package Microsoft.Extensions.Hosting --version 8.0.1", text)
                self.assertIn("examples/HttpWorker", text)
                self.assertIn("make compose-latest-up", text)
                self.assertIn("pipelogiq-app:8081", text)
                self.assertNotRegex(text, r"v0\.5\.0\+|or later 0\.5\.x")


if __name__ == "__main__":
    unittest.main()
