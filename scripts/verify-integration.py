#!/usr/bin/env python3
"""Run the SDK against a disposable local server, broker and stores.

Requires Docker, Go, Python 3 and .NET 8. Usage:
  DOTNET=/path/to/dotnet python3 scripts/verify-integration.py --server ../pipelogiq
Builds the server's current migration Dockerfile by default. LIQUIBASE_IMAGE may
select an independently verified image; override images are never removed.
No existing containers or databases are reused or removed.
"""
import argparse
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import time
import urllib.request
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--server", type=Path, default=Path("../pipelogiq"))
parser.add_argument("--repeat", type=int, default=3)
args = parser.parse_args()
if args.repeat < 1:
    parser.error("--repeat must be positive")
sdk = Path(__file__).resolve().parents[1]
server = args.server.resolve()
if not (server / "apps/go/go.mod").is_file():
    parser.error("--server must point to the Pipelogiq server repository")
dotnet = os.environ.get("DOTNET", "dotnet")
go = os.environ.get("GO", "go")
run_id = "sdk-verify-" + uuid.uuid4().hex[:12]
output = sdk / "artifacts" / run_id
output.mkdir(parents=True)
processes = []
containers = []
network_created = False
migration_image = os.environ.get("LIQUIBASE_IMAGE", "").strip()
owned_migration_image = None
print(f"Verification logs and TRX: {output}", flush=True)


def run(command, name, cwd=sdk, env=None, timeout=300):
    print(name, flush=True)
    with (output / (name + ".log")).open("w") as log:
        subprocess.run(command, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=timeout)


def docker(*command):
    return subprocess.check_output(["docker", *command], text=True).strip()


def start_container(suffix, image, port, *environment):
    name = run_id + "-" + suffix
    command = ["run", "-d", "--name", name, "--network", run_id, "-p", f"127.0.0.1::{port}"]
    for item in environment:
        command += ["-e", item]
    docker(*command, image)
    containers.append(name)
    host_port = int(docker("port", name, str(port)).rsplit(":", 1)[1])
    return name, host_port


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


try:
    if not migration_image:
        owned_migration_image = run_id + "-migrate:local"
        run(["docker", "build", "-f", str(server / "infra/docker/Dockerfile.migrate"),
             "-t", owned_migration_image, str(server)], "build-migration-image", timeout=600)
        migration_image = owned_migration_image
    # Resolve the tag once so both migration passes use the exact same image.
    migration_image = docker("image", "inspect", "--format", "{{.Id}}", migration_image)
    (output / "migration-image.json").write_text(json.dumps({"image": migration_image,
        "builtFromServerDockerfile": owned_migration_image is not None}, indent=2) + "\n")
    docker("network", "create", run_id)
    network_created = True
    pg, pg_port = start_container("pg", "postgres:16-alpine", 5432, "POSTGRES_USER=sdk", "POSTGRES_PASSWORD=sdk-test-only", "POSTGRES_DB=sdk")
    rabbit, rabbit_port = start_container("rabbit", "rabbitmq:3.13-management", 5672)
    redis, redis_port = start_container("redis", "redis:7-alpine", 6379)
    for name, command in [(pg, ["pg_isready", "-U", "sdk", "-d", "sdk"]), (rabbit, ["rabbitmq-diagnostics", "-q", "ping"]), (redis, ["redis-cli", "ping"])]:
        ready = False
        for _ in range(60):
            if subprocess.run(["docker", "exec", name, *command], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode == 0:
                ready = True
                break
            time.sleep(1)
        if not ready:
            raise RuntimeError(f"Container did not become ready: {name}")
    migration_container = run_id + "-migrate"
    containers.append(migration_container)
    migration = ["docker", "run", "--rm", "--name", migration_container, "--network", run_id, "-v", f"{server / 'database'}:/liquibase/database:ro", migration_image, "--searchPath=/liquibase", "--changeLogFile=database/changelog.xml", f"--url=jdbc:postgresql://{pg}:5432/sdk", "--username=sdk", "--password=sdk-test-only", "update"]
    run(migration, "migrate")
    run(migration, "migrate-repeat")
    run([go, "build", "-o", str(output / "api"), "./cmd/api"], "build-api", server / "apps/go")
    run([go, "build", "-o", str(output / "worker"), "./cmd/worker"], "build-worker", server / "apps/go")
    api_port = free_port()
    api_key = "sdk-integration-" + secrets.token_hex(16)
    env = os.environ.copy()
    env.update(APP_ID=run_id, DATABASE_URL=f"postgres://sdk:sdk-test-only@127.0.0.1:{pg_port}/sdk?sslmode=disable",
               RABBITMQ_URL=f"amqp://guest:guest@127.0.0.1:{rabbit_port}/", WORKER_RABBITMQ_URL=f"amqp://guest:guest@127.0.0.1:{rabbit_port}/",
               JWT_SECRET=secrets.token_hex(32), BOOTSTRAP_APPLICATION_NAME=run_id, BOOTSTRAP_APPLICATION_APP_ID="", BOOTSTRAP_API_KEY=api_key,
               HTTP_ADDR=f"127.0.0.1:{free_port()}", EXTERNAL_HTTP_ADDR=f"127.0.0.1:{api_port}", WORKER_HEARTBEAT_INTERVAL="1s",
               RABBIT_DLQ_TTL="1s", POLL_INTERVAL="100ms", SCHEDULER_POLL_INTERVAL="100ms", LOG_LEVEL="warn")
    for binary in ("api", "worker"):
        env["METRICS_ADDR"] = f"127.0.0.1:{free_port()}"
        with (output / (binary + ".log")).open("w") as log:
            processes.append(subprocess.Popen([str(output / binary)], env=env, stdout=log, stderr=subprocess.STDOUT))
    for _ in range(60):
        if any(process.poll() is not None for process in processes):
            raise RuntimeError("Server exited during startup; inspect api.log and worker.log")
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{api_port}/healthz", timeout=1):
                break
        except OSError:
            time.sleep(1)
    else:
        raise RuntimeError("API did not become ready")
    test_env = os.environ.copy()
    test_env.update(PIPELOGIQ_TEST_API_URL=f"http://127.0.0.1:{api_port}", PIPELOGIQ_TEST_API_KEY=api_key,
                    PIPELOGIQ_TEST_REDIS=f"127.0.0.1:{redis_port}",
                    PIPELOGIQ_TEST_POSTGRES=f"Host=127.0.0.1;Port={pg_port};Database=sdk;Username=sdk;Password=sdk-test-only",
                    PIPELOGIQ_TEST_DATABASE_URL=env["DATABASE_URL"], PIPELOGIQ_TEST_RABBITMQ_URL=env["RABBITMQ_URL"], PIPELOGIQ_SDK_CONTRACT_FIXTURE=str(output / "sdk-contracts.json"))
    for configuration in ("Debug", "Release"):
        run([dotnet, "build", "PipelogiqSdk.sln", "-c", configuration, "--artifacts-path", str(output / "build")], "build-" + configuration, env=test_env)
        for repeat in range(1, args.repeat + 1):
            name = f"tests-{configuration}-{repeat}"
            run([dotnet, "test", "PipelogiqSdk.sln", "-c", configuration, "--no-build", "--artifacts-path", str(output / "build"), "--logger", "trx", "--results-directory", str(output / name)], name, env=test_env)
            run(["python3", "scripts/check-trx.py", str(output / name)], "check-" + name)
    run([go, "test", "-race", "./...", "-count=2"], "go-race-contracts", server / "apps/go", test_env)
    # dotnet list package on SDK 8 reads the normal assets location, not --artifacts-path.
    run([dotnet, "restore", "PipelogiqSdk.sln"], "restore-for-audit", env=test_env)
    run([dotnet, "list", "PipelogiqSdk.sln", "package", "--vulnerable", "--include-transitive", "--format", "json"], "vulnerabilities", env=test_env)
    run(["python3", "scripts/check-vulnerabilities.py", str(output / "vulnerabilities.log")], "check-vulnerabilities")
    run(["bash", "scripts/verify-packages.sh", "--artifacts-path", str(output / "build")], "packages", env=test_env)
    print(f"Verification passed. Logs and TRX: {output}", flush=True)
finally:
    for process in processes:
        if process.poll() is None:
            process.terminate()
    for process in processes:
        try:
            process.wait(timeout=12)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
    for name in reversed(containers):
        subprocess.run(["docker", "rm", "-f", name], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if network_created:
        subprocess.run(["docker", "network", "rm", run_id], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if owned_migration_image:
        subprocess.run(["docker", "image", "rm", owned_migration_image], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
