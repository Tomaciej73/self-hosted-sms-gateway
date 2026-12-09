"""Stop a disposable Docker instance while its mock send is in progress."""

import http.cookiejar
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile
import time
import urllib.parse
import urllib.request
import uuid

root = Path(__file__).resolve().parents[2]
image = sys.argv[1]
project = "smsgw-crash-" + secrets.token_hex(6)
password = "Aa1!" + secrets.token_hex(20)
environment = dict(os.environ, SMS_GATEWAY_IMAGE=image, SMS_GATEWAY_BIND="127.0.0.1",
                   SMS_GATEWAY_HOST_PORT="0", SMS_GATEWAY_PORT="8080", SMS_GATEWAY_ENVIRONMENT="Development",
                   SMS_GATEWAY_AUTO_MIGRATE="true", SMS_GATEWAY_HEALTH_INTERVAL="2s", SMS_GATEWAY_RESTART="no",
                   SMS_GATEWAY_ALLOW_LIVE_PROVIDERS="false", SMS_GATEWAY_SMSIK_CONTRACT_APPROVED="false",
                   Gateway__Bootstrap__UserName="fixture", Gateway__Bootstrap__Password=password)
opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))


def run(*args, capture=False, check=True):
    return subprocess.run(args, cwd=root, env=environment, check=check, text=True, capture_output=capture)


def call(address, route, fields=None, body=None, headers=None):
    request = urllib.request.Request(address + route, headers=headers or {})
    if fields is not None:
        request.data = urllib.parse.urlencode(fields).encode()
    if body is not None:
        request.data = json.dumps(body).encode()
        request.add_header("Content-Type", "application/json")
    with opener.open(request, timeout=5) as response:
        return response.status, response.read().decode()


def post_form(address, page, action, fields):
    _, html = call(address, page)
    fields["__RequestVerificationToken"] = re.search(
        r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', html
    )[1]
    return call(address, action, fields=fields)[1]


def poll(address, path, headers, expected, timeout):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        status, data = call(address, path, headers=headers)
        assert status == 200
        item = json.loads(data)
        if item["status"] == expected:
            return item
        time.sleep(0.25)
    raise AssertionError("Expected persisted state " + expected)


with tempfile.TemporaryDirectory(prefix="smsgw-crash-fixture-") as directory:
    override = Path(directory) / "compose.yaml"
    override.write_text(
        """services:
  gateway:
    environment:
      Gateway__Defaults__SendingEnabled: "true"
      Gateway__Defaults__DryRun: "true"
      Gateway__MockSendDelayMilliseconds: "7000"
      Gateway__WorkerPollSeconds: "1"
      Gateway__PollStatusSeconds: "1"
      Gateway__LeaseSeconds: "12"
      Gateway__ProviderTimeoutSeconds: "5"
""",
        encoding="utf-8",
    )
    command = ("docker", "compose", "--env-file", "/dev/null", "-p", project,
               "-f", str(root / "compose.yaml"), "-f", str(override))

    def compose(*args, **kwargs):
        return run(*command, *args, **kwargs)

    def origin():
        return "http://" + compose("port", "gateway", "8080", capture=True).stdout.strip()

    try:
        compose("run", "--rm", "--no-deps", "-e", "Gateway__Bootstrap__UserName",
                "-e", "Gateway__Bootstrap__Password", "gateway", "--bootstrap-admin")
        compose("up", "-d", "--no-build", "--wait", "--wait-timeout", "30")
        address = origin()
        post_form(address, "/admin/login", "/admin/sign-in", {"username": "fixture", "password": password})
        html = post_form(address, "/admin/applications", "/admin/action/application",
                         {"name": "Crash fixture", "enabled": "true"})
        app = re.search(r'name="applicationId" value="([^"]+)"', html)[1]
        html = post_form(address, "/admin/applications", "/admin/action/api-key",
                         {"applicationId": app, "name": "Crash fixture"})
        key = re.search(r"<textarea[^>]*>\s*([a-f0-9.]{81})\s*</textarea>", html)[1]
        idempotency_key = str(uuid.uuid4())
        credentials = {"X-API-Key": key, "Idempotency-Key": idempotency_key}
        payload = {"recipient": "+48500000000", "message": "Mock crash fixture", "ttlSeconds": 90}

        http_status, data = call(address, "/api/v1/messages", body=payload, headers=credentials)
        assert http_status == 202
        message_path = "/api/v1/messages/" + json.loads(data)["id"]
        processing = poll(address, message_path, credentials, "Processing", 8)
        assert processing["attemptCount"] == 1
        container = compose("ps", "-q", "gateway", capture=True).stdout.strip()
        assert container
        run("docker", "kill", "--signal", "SIGKILL", container)
        compose("up", "-d", "--no-build", "--wait", "--wait-timeout", "30")
        address = origin()
        delivered = poll(address, message_path, credentials, "Delivered", 32)
        assert delivered["isSimulated"] and delivered["attemptCount"] == 2

        http_status, data = call(address, "/api/v1/messages", body=payload, headers=credentials)
        assert http_status == 200 and json.loads(data)["id"] == delivered["id"]
        assert json.loads(call(address, "/api/v1/messages", headers=credentials)[1])["total"] == 1
        print("Crash recovery QA passed: killed during Mock send, one delivered message, two attempts.")
    finally:
        compose("down", "--volumes", check=False)
