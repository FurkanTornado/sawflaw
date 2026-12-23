#!/usr/bin/env python3
"""Snapshot or restore all persistent data for one explicitly selected Compose project."""
import argparse
import json
import os
from pathlib import Path, PurePosixPath
import subprocess
import sys
import tarfile
import tempfile

root = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser()
parser.add_argument("--env-file", type=Path, required=True)
parser.add_argument("--project", required=True)
parser.add_argument("--target", choices=("mac", "server"), default="mac")
parser.add_argument("operation", choices=("backup", "restore"))
parser.add_argument("directory", type=Path)
parser.add_argument("--replace", action="store_true", help="Explicitly allow replacing existing data")
args = parser.parse_args()
if not args.project or any(c not in "abcdefghijklmnopqrstuvwxyz0123456789_-" for c in args.project):
    parser.error("Geçersiz proje adı")
directory = args.directory.resolve()
compose = ["docker", "compose", "--env-file", str(args.env_file.resolve()), "-p", args.project,
           "-f", str(root / "infra/compose.yml"), "-f", str(root / f"infra/compose.{args.target}.yml")]

def run(*command, **kwargs):
    return subprocess.run(compose + list(command), check=True, **kwargs)

def output(*command):
    return run(*command, stdout=subprocess.PIPE, text=True).stdout.strip()

def sql(statement):
    return output("exec", "-T", "db", "sh", "-c",
                  'exec psql -X -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Atqc "$1"',
                  "sh", statement)

def archive(script, **kwargs):
    return run("run", "--rm", "--no-deps", "-T", "archive", "-c", script, **kwargs)

def validate_tar(path):
    with tarfile.open(path, "r:") as stream:
        for member in stream:
            name = PurePosixPath(member.name)
            if name.is_absolute() or ".." in name.parts or not (member.isfile() or member.isdir()):
                raise ValueError(f"Unsafe archive entry in {path.name}")

# Build separately so progress messages can never enter a binary tar stream.
run("build", "archive", stdout=sys.stderr)

if args.operation == "backup":
    if directory.exists() or directory.is_relative_to(root):
        parser.error("Yedek için depo dışında, henüz olmayan bir klasör seçin.")
    directory.parent.mkdir(parents=True, exist_ok=True)
    os.umask(0o077)
    running = set(output("ps", "--status", "running", "--services").splitlines())
    if "db" not in running:
        parser.error("Veritabanı çalışıyor olmalı.")
    stopped = sorted(running & {"api", "worker"})
    try:
        if stopped:
            run("stop", *stopped)
        # Publish the directory only after all three exports succeed.
        with tempfile.TemporaryDirectory(dir=directory.parent) as temp:
            staging = Path(temp) / "snapshot"
            staging.mkdir()
            with (staging / "database.dump").open("wb") as f:
                run("exec", "-T", "db", "sh", "-c",
                    'exec pg_dump -Fc -U "$POSTGRES_USER" -d "$POSTGRES_DB"', stdout=f)
            for name, variable in (("media", "MEDIA_PATH"), ("keys", "KEYS_PATH")):
                with (staging / f"{name}.tar").open("wb") as f:
                    archive(f'exec tar -C "${variable}" -cf - .', stdout=f)
                validate_tar(staging / f"{name}.tar")
            (staging / "snapshot.json").write_text(json.dumps({"format": 1, "project": args.project}))
            staging.rename(directory)
    finally:
        if stopped:
            run("start", *stopped)
    print(f"Yedek hazır: {directory}")
else:
    if not directory.is_dir() or json.loads((directory / "snapshot.json").read_text()).get("format") != 1:
        parser.error("Geçerli bir yedek klasörü gerekli.")
    for name in ("media", "keys"):
        validate_tar(directory / f"{name}.tar")
    if not (directory / "database.dump").stat().st_size:
        parser.error("Veritabanı yedeği boş.")
    running = set(output("ps", "--status", "running", "--services").splitlines())
    if running - {"db"}:
        parser.error("Geri yüklemeden önce db dışındaki servisleri durdurun.")
    run("up", "-d", "--wait", "db")
    tables = sql("SELECT count(*) FROM pg_tables WHERE schemaname = 'public'")
    check = subprocess.run(compose + ["run", "--rm", "--no-deps", "-T", "archive", "-c",
        'test -z "$(find "$MEDIA_PATH" "$KEYS_PATH" -mindepth 1 -print -quit)"'],
        stdout=subprocess.DEVNULL).returncode == 0
    if (tables != "0" or not check) and not args.replace:
        parser.error("Ortam dolu. Üzerine yazmak için açıkça --replace kullanın.")
    if args.replace:
        sql("DROP SCHEMA public CASCADE; CREATE SCHEMA public AUTHORIZATION CURRENT_USER")
        archive('find "$MEDIA_PATH" "$KEYS_PATH" -mindepth 1 -maxdepth 1 -exec rm -rf -- {} +')
    with (directory / "database.dump").open("rb") as f:
        run("exec", "-T", "db", "sh", "-c",
            'exec pg_restore --exit-on-error --no-owner --no-privileges -U "$POSTGRES_USER" -d "$POSTGRES_DB"', stdin=f)
    for name, variable in (("media", "MEDIA_PATH"), ("keys", "KEYS_PATH")):
        with (directory / f"{name}.tar").open("rb") as f:
            archive(f'exec tar -C "${variable}" -xf -', stdin=f)
    print("Geri yükleme tamamlandı. Servisleri başlatıp doğrulayın.")
