#!/usr/bin/env python3
"""Localhost fake-feed regression harness for nuget-immutable-push.py."""
from __future__ import annotations

import io
import json
import os
import re
import struct
import subprocess
import tempfile
import threading
import zlib
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
PUSH_SCRIPT = ROOT / "scripts" / "nuget-immutable-push.py"
PACKAGE_RE = re.compile(r"^(.+)\.(\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?)\.(?:nupkg|snupkg)$")


class FakeFeed:
    def __init__(self) -> None:
        self.store: dict[str, bytes] = {}
        self.push_bodies: list[bytes] = []
        self.push_auth: list[str | None] = []
        self.push_content_types: list[str | None] = []
        self.push_protocol_versions: list[str | None] = []
        self.push_endpoints: list[str] = []
        self.symbol_files: set[str] = set()

        outer = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def _send(self, code: int, body: bytes = b"", content_type: str = "application/octet-stream") -> None:
                self.send_response(code)
                self.send_header("Content-Length", str(len(body)))
                self.send_header("Content-Type", content_type)
                self.end_headers()
                self.wfile.write(body)

            def do_GET(self) -> None:
                if self.path == "/v3/index.json":
                    host = self.headers["Host"]
                    body = json.dumps({"resources": [
                        {"@id": f"http://{host}/v3-flatcontainer", "@type": "PackageBaseAddress/3.0.0"},
                        {"@id": f"http://{host}/api/v2/package", "@type": "PackagePublish/2.0.0"},
                        {"@id": f"http://{host}/api/v2/symbolpackage", "@type": "SymbolPackagePublish/4.9.0"},
                    ]}).encode()
                    self._send(200, body, "application/json")
                    return
                if self.path in outer.store:
                    self._send(200, outer.store[self.path])
                    return
                self._send(404, b"not found")

            def do_PUT(self) -> None:
                is_symbol_push = self.path == "/api/v2/symbolpackage"
                if self.path not in ("/api/v2/package", "/api/v2/symbolpackage"):
                    self._send(404, b"bad push")
                    return
                outer.push_endpoints.append(self.path)
                body = self.rfile.read(int(self.headers["Content-Length"]))
                outer.push_auth.append(self.headers.get("X-NuGet-ApiKey"))
                outer.push_protocol_versions.append(self.headers.get("X-NuGet-Protocol-Version"))
                content_type = self.headers.get("Content-Type", "")
                outer.push_content_types.append(content_type)
                type_match = re.match(r'^multipart/form-data; boundary=(.+)$', content_type)
                if not type_match:
                    self._send(400, b"publish body must be multipart/form-data")
                    return
                boundary = type_match.group(1).strip('"').encode()
                closing = b"\r\n--" + boundary + b"--\r\n"
                try:
                    payload_start = body.index(b"\r\n\r\n") + 4
                    payload_end = body.rindex(closing)
                    payload = body[payload_start:payload_end]
                except ValueError:
                    self._send(400, b"bad multipart")
                    return
                outer.push_bodies.append(payload)
                header = body.split(b"\r\n", 2)[1].decode("utf-8", errors="replace")
                match = re.search(r'filename="([^"]+\.(?:nupkg|snupkg))"', header)
                if not match:
                    self._send(400, b"missing package filename")
                    return
                package_match = PACKAGE_RE.match(match.group(1))
                if not package_match:
                    self._send(400, b"bad package filename")
                    return
                filename = match.group(1)
                if is_symbol_push:
                    if filename in outer.symbol_files:
                        self._send(409, b"symbol package already exists")
                        return
                    outer.symbol_files.add(filename)
                else:
                    package_id, version = package_match.groups()
                    key = f"/v3-flatcontainer/{package_id.lower()}/{version.lower()}/{package_id.lower()}.{version.lower()}.nupkg"
                    outer.store[key] = payload
                self._send(201, b"created")

        self.server = HTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    @property
    def url(self) -> str:
        return f"http://127.0.0.1:{self.server.server_port}"

    def close(self) -> None:
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=5)


def run_push(feed_url: str, packages: list[Path]) -> subprocess.CompletedProcess[str]:
    env = dict(os.environ)
    env["NUGET_PUSH_API_KEY"] = "fake-key"
    return subprocess.run(
        ["python3", str(PUSH_SCRIPT), "--feed-url", feed_url, *[str(path) for path in packages]],
        text=True,
        capture_output=True,
        env=env,
        check=False,
    )


def package_bytes(payload: bytes) -> bytes:
    stream = io.BytesIO()
    with ZipFile(stream, "w", ZIP_DEFLATED) as package:
        entry = ZipInfo("content.txt", date_time=(1980, 1, 1, 0, 0, 0))
        entry.compress_type = ZIP_DEFLATED
        package.writestr(entry, payload)
    return stream.getvalue()


def write_pkg(directory: Path, package_id: str, version: str, payload: bytes) -> Path:
    path = directory / f"{package_id}.{version}.nupkg"
    path.write_bytes(package_bytes(payload))
    return path


def end_of_central_directory(data: bytes) -> tuple[int, tuple[int, int, int, int, int, int, int, int]]:
    signature = b"PK\x05\x06"
    position = data.rfind(signature, max(0, len(data) - 22 - 65535))
    if position < 0:
        raise AssertionError("test package has no end-of-central-directory record")
    return position, struct.unpack_from("<IHHHHIIH", data, position)


def add_repository_signature_shape(data: bytes, payload: bytes = b"test-repository-signature") -> bytes:
    """Append a .signature.p7s zip entry in the same structural position NuGet
    repository signing uses. This is a shape fixture, not a cryptographic signature."""
    name = b".signature.p7s"
    eocd_position, values = end_of_central_directory(data)
    _, disk, cd_disk, entries_disk, entries_total, cd_size, cd_offset, comment_length = values
    if cd_offset + cd_size != eocd_position:
        raise AssertionError("test package central directory is not contiguous")

    crc = zlib.crc32(payload) & 0xFFFFFFFF
    dos_time = 0
    dos_date = 33
    local_header = struct.pack(
        "<IHHHHHIIIHH",
        0x04034B50, 20, 0, 0, dos_time, dos_date,
        crc, len(payload), len(payload), len(name), 0,
    ) + name + payload
    central_header = struct.pack(
        "<I6H3I5H2I",
        0x02014B50, 20, 20, 0, 0, dos_time, dos_date,
        crc, len(payload), len(payload), len(name), 0, 0, 0, 0, 0, cd_offset,
    ) + name

    comment = data[eocd_position + 22:eocd_position + 22 + comment_length]
    updated_eocd = struct.pack(
        "<IHHHHIIH",
        0x06054B50,
        disk,
        cd_disk,
        entries_disk + 1,
        entries_total + 1,
        cd_size + len(central_header),
        cd_offset + len(local_header),
        comment_length,
    ) + comment
    return data[:cd_offset] + local_header + data[cd_offset:eocd_position] + central_header + updated_eocd


def remote_path(package_id: str, version: str) -> str:
    return f"/v3-flatcontainer/{package_id.lower()}/{version.lower()}/{package_id.lower()}.{version.lower()}.nupkg"


def main() -> int:
    feed = FakeFeed()
    try:
        with tempfile.TemporaryDirectory() as td:
            temp = Path(td)
            package = write_pkg(temp, "PubSoft.Demo", "1.0.0-alpha.1", b"first-bits\r\n--not-the-boundary\r\n tail")
            symbol_package = package.with_suffix(".snupkg")
            symbol_package.write_bytes(b"symbol-bits\r\n--not-the-boundary\r\n tail")

            first = run_push(feed.url, [package])
            assert first.returncode == 0, first.stderr + first.stdout
            assert len(feed.push_bodies) == 2, first.stdout
            assert feed.push_bodies[0] == package.read_bytes()
            assert feed.push_bodies[1] == b"symbol-bits\r\n--not-the-boundary\r\n tail"
            assert feed.push_auth == ["fake-key", "fake-key"]
            assert feed.push_endpoints == ["/api/v2/package", "/api/v2/symbolpackage"]
            assert feed.push_content_types[0].startswith("multipart/form-data; boundary=")
            assert feed.push_protocol_versions == ["4.1.0", "4.1.0"]

            second = run_push(feed.url, [package])
            assert second.returncode == 0, second.stderr + second.stdout
            assert len(feed.push_bodies) == 3, "identical rerun repushed the main package or skipped symbol idempotency"
            assert feed.push_endpoints[-1] == "/api/v2/symbolpackage"
            assert "identical" in second.stdout
            assert "symbols already present" in second.stdout

            # nuget.org repository-signing mutates the stored zip shape by appending
            # .signature.p7s. The same uploaded content must still be an idempotent hit.
            key = remote_path("PubSoft.Demo", "1.0.0-alpha.1")
            feed.store[key] = add_repository_signature_shape(feed.store[key])
            signed_retry = run_push(feed.url, [package])
            assert signed_retry.returncode == 0, signed_retry.stderr + signed_retry.stdout
            assert len(feed.push_bodies) == 4, "repository-signed remote copy triggered a main-package repush"
            assert feed.push_endpoints[-1] == "/api/v2/symbolpackage"
            assert "identical" in signed_retry.stdout
            assert "symbols already present" in signed_retry.stdout

            package = write_pkg(temp, "PubSoft.Demo", "1.0.0-alpha.1", b"different-bits")
            refused = run_push(feed.url, [package])
            assert refused.returncode == 2, (refused.returncode, refused.stderr, refused.stdout)
            assert len(feed.push_bodies) == 4, "different content must be refused before push"
            assert "remote content differs" in refused.stderr
            assert "contentHash=" in refused.stderr

            # Wave-atomic preflight: when one package differs, even a missing package
            # in the same invocation must not be uploaded.
            missing = write_pkg(temp, "PubSoft.DemoTwo", "1.0.0-alpha.1", b"missing-bits")
            before = len(feed.push_bodies)
            mixed = run_push(feed.url, [package, missing])
            assert mixed.returncode == 2, (mixed.returncode, mixed.stderr, mixed.stdout)
            assert len(feed.push_bodies) == before, "mixed wave leaked a partial push"
            assert remote_path("PubSoft.DemoTwo", "1.0.0-alpha.1") not in feed.store

        print("nuget immutable push fake-feed harness passed")
        return 0
    finally:
        feed.close()


if __name__ == "__main__":
    raise SystemExit(main())
