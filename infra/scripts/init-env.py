#!/usr/bin/env python3
"""Create a private local environment file without overwriting an existing one."""
import argparse
import os
from pathlib import Path
import secrets

parser = argparse.ArgumentParser()
parser.add_argument("--model", required=True, type=Path)
parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parents[2] / ".env")
parser.add_argument("--project", default="sawflaw")
parser.add_argument("--api-port", type=int, default=5055)
parser.add_argument("--panel-port", type=int, default=5173)
args = parser.parse_args()
model = args.model.resolve()
if not model.is_file() or any(c in str(model) for c in "\n\r'$#"):
    parser.error("Model mevcut bir dosya olmalı ve .env özel karakterleri içermemeli.")
if not all(1 <= p <= 65535 for p in (args.api_port, args.panel_port)):
    parser.error("Port 1–65535 arasında olmalı.")
if not args.project or not all(c.islower() or c.isdigit() or c in "_-" for c in args.project) or not args.project[0].isalnum():
    parser.error("Geçersiz Compose proje adı.")
values = {
    "COMPOSE_PROJECT_NAME": args.project, "DB_HOST": "db", "DB_PORT": 5432, "DB_NAME": "sawflaw",
    "DB_USER": "sawflaw", "DB_PASSWORD": secrets.token_hex(24),
    "PGDATA_PATH": "/var/lib/postgresql/data", "AUTH_SIGNING_KEY": secrets.token_hex(32),
    "INTERNAL_TOKEN": secrets.token_hex(32), "MEDIA_PATH": "/var/lib/sawflaw/media",
    "KEYS_PATH": "/var/lib/sawflaw/keys", "MODEL_HOST_PATH": str(model),
    "MODEL_CONTAINER_PATH": "/models/model.pt", "MODEL_VERSION": "sawflaw-yolo11s-sawflawv2-g07p01-20261226-v1",
    "MODEL_CONFIDENCE": "0.1454356163740158", "MODEL_MIN_CONFIDENCE": "0.13630038499832153",
    "MODEL_POLICY_VERSION": "provisional-sawflawv2-g07p01-val-conf-0.1454356-min-0.13630038499832153-v2",
    "CONTRACT_VERSION": "g04-mock-v1", "INFERENCE_PORT": 8000,
    "INFERENCE_INTERNAL_URL": "http://inference:8000", "API_PORT": 8080,
    "API_INTERNAL_URL": "http://api:8080", "PANEL_PORT": 8080,
    "API_PUBLIC_PORT": args.api_port, "PANEL_PUBLIC_PORT": args.panel_port,
    "MAC_API_BIND": "0.0.0.0", "MAC_PANEL_BIND": "127.0.0.1",
    "SERVER_API_BIND": "127.0.0.1", "SERVER_PANEL_BIND": "127.0.0.1",
    "LOG_MAX_SIZE": "10m", "LOG_MAX_FILES": 3,
}
# Single quotes preserve spaces in Compose dotenv values.
content = "".join(f"{key}='{value}'\n" for key, value in values.items())
fd = os.open(args.output, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
with os.fdopen(fd, "w") as output:
    output.write(content)
print(f"Created {args.output}")
