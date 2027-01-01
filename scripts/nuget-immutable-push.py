#!/usr/bin/env python3
"""Hash-aware immutable NuGet push.

Preflight-probes every package at the target feed before pushing anything:
missing packages are pushed, packages with the same NuGet content hash are treated
as an idempotent success even when a feed repository-signed the stored copy, and
same-version different-content packages abort the whole wave.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import re
import struct
import sys
import urllib.error
import urllib.request
import uuid
from dataclasses import dataclass
from pathlib import Path

PACKAGE_FILE_RE = re.compile(r"^(.+)\.(\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?)$")
USER_AGENT = "PubSoft-Immutable-Push/1.0"


@dataclass(frozen=True)
class PackageArtifact:
    path: Path
    package_id: str
    version: str
    sha256: str
    content_hash: str


@dataclass(frozen=True)
class FeedEndpoints:
    root: str
    service_index: str
    package_base: str
    publish: str
    symbol_publish: str | None


def fail(message: str) -> None:
    print(f"FAIL: {message}", file=sys.stderr)
    raise SystemExit(2)


def normalize_feed_url(feed_url: str) -> tuple[str, str]:
    feed_url = feed_url.rstrip("/")
    if not feed_url:
        fail("feed URL is empty")
    if feed_url.endswith("/v3/index.json"):
        return feed_url[: -len("/v3/index.json")], feed_url
    return feed_url, f"{feed_url}/v3/index.json"


def request(
    url: str,
    api_key: str | None,
    method: str = "GET",
    data: bytes | None = None,
    content_type: str = "application/octet-stream",
) -> urllib.request.Request:
    headers = {"User-Agent": USER_AGENT}
    if api_key:
        headers["X-NuGet-ApiKey"] = api_key
    if data is not None:
        headers["Content-Type"] = content_type
    return urllib.request.Request(url, data=data, headers=headers, method=method)


def read_url(url: str, api_key: str | None, timeout: float = 30.0) -> bytes:
    try:
        with urllib.request.urlopen(request(url, api_key), timeout=timeout) as response:
            return response.read()
    except urllib.error.HTTPError:
        raise
    except Exception as exc:  # network/TLS/proxy errors are operational failures, not "missing package"
        raise RuntimeError(f"GET {url} failed: {exc}") from exc


def load_json_url(url: str, api_key: str | None) -> dict:
    try:
        return json.loads(read_url(url, api_key).decode("utf-8"))
    except urllib.error.HTTPError as exc:
        raise RuntimeError(f"GET {url} returned HTTP {exc.code}") from exc
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise RuntimeError(f"GET {url} did not return valid service-index JSON") from exc


def resource_url(service_index: dict, type_prefix: str) -> str | None:
    for resource in service_index.get("resources", []):
        resource_type = resource.get("@type")
        if isinstance(resource_type, str) and resource_type.startswith(type_prefix):
            resource_id = resource.get("@id")
            if isinstance(resource_id, str) and resource_id:
                return resource_id.rstrip("/")
    return None


def resolve_feed(feed_url: str, api_key: str | None) -> FeedEndpoints:
    root, index_url = normalize_feed_url(feed_url)
    try:
        service_index = load_json_url(index_url, api_key)
    except RuntimeError as exc:
        fail(str(exc))
    package_base = resource_url(service_index, "PackageBaseAddress/")
    if not package_base:
        fail(f"feed service index exposes no PackageBaseAddress resource: {index_url}")
    publish = resource_url(service_index, "PackagePublish/") or f"{root}/api/v2/package"
    symbol_publish = resource_url(service_index, "SymbolPackagePublish/")
    return FeedEndpoints(root=root, service_index=index_url, package_base=package_base, publish=publish, symbol_publish=symbol_publish)


@dataclass
class CentralDirectoryRecord:
    position: int
    offset: int
    header_size: int
    filename: bytes
    flags: int
    file_entry_total_size: int = 0


def read_u16(data: bytes, offset: int) -> int:
    return struct.unpack_from("<H", data, offset)[0]


def read_u32(data: bytes, offset: int) -> int:
    return struct.unpack_from("<I", data, offset)[0]


def parse_end_of_central_directory(data: bytes) -> dict[str, int]:
    signature = b"PK\x05\x06"
    search_start = max(0, len(data) - 22 - 65535)
    position = data.rfind(signature, search_start)
    while position >= 0:
        if position + 22 <= len(data):
            comment_length = read_u16(data, position + 20)
            if position + 22 + comment_length == len(data):
                values = struct.unpack_from("<IHHHHIIH", data, position)
                result = {
                    "position": position,
                    "disk": values[1],
                    "cd_disk": values[2],
                    "entries_disk": values[3],
                    "entries_total": values[4],
                    "cd_size": values[5],
                    "cd_offset": values[6],
                    "comment_length": values[7],
                }
                if result["disk"] != 0 or result["cd_disk"] != 0 or result["entries_disk"] != result["entries_total"]:
                    raise ValueError("multi-disk zip archives are not supported")
                if result["entries_total"] == 0xFFFF or result["cd_size"] == 0xFFFFFFFF or result["cd_offset"] == 0xFFFFFFFF:
                    raise ValueError("zip64 packages are not supported by the content-hash probe")
                if result["cd_offset"] + result["cd_size"] != position:
                    raise ValueError("zip central directory is not contiguous with its end record")
                return result
        position = data.rfind(signature, search_start, position)
    raise ValueError("zip end-of-central-directory record not found")


def parse_central_directory(data: bytes, eocd: dict[str, int]) -> list[CentralDirectoryRecord]:
    records: list[CentralDirectoryRecord] = []
    position = eocd["cd_offset"]
    central_end = eocd["cd_offset"] + eocd["cd_size"]
    while position + 4 <= len(data) and data[position:position + 4] == b"PK\x01\x02":
        if position + 46 > len(data):
            raise ValueError("truncated zip central directory header")
        values = struct.unpack_from("<I6H3I5H2I", data, position)
        flags = values[3]
        filename_length = values[10]
        extra_length = values[11]
        comment_length = values[12]
        local_offset = values[16]
        header_size = 46 + filename_length + extra_length + comment_length
        if position + header_size > len(data):
            raise ValueError("truncated zip central directory variable fields")
        filename = data[position + 46:position + 46 + filename_length]
        records.append(CentralDirectoryRecord(
            position=position,
            offset=local_offset,
            header_size=header_size,
            filename=filename,
            flags=flags,
        ))
        position += header_size
    if position != central_end:
        raise ValueError("zip central directory size does not match its records")
    if len(records) != eocd["entries_total"]:
        raise ValueError("zip central directory entry count does not match its end record")
    if not records:
        raise ValueError("zip central directory is empty")
    return records


def nuget_content_hash(data: bytes) -> str:
    """NuGet lockfile content hash: raw SHA512 for unsigned packages, or the
    signature-neutral SHA512 shape for repository/author-signed packages."""
    try:
        eocd = parse_end_of_central_directory(data)
        records = parse_central_directory(data, eocd)
    except struct.error as exc:
        raise ValueError("invalid zip structure") from exc

    signature_indexes = [
        index for index, record in enumerate(records)
        if record.filename == b".signature.p7s" and not record.flags & (1 << 11)
    ]
    if not signature_indexes:
        return base64.b64encode(hashlib.sha512(data).digest()).decode("ascii")
    if len(signature_indexes) != 1:
        raise ValueError("package contains multiple .signature.p7s entries")

    signature_record = records[signature_indexes[0]]
    start_of_local_file_headers = min(record.offset for record in records)
    start_of_central_directory = min(record.position for record in records)

    ordered_records = sorted(records, key=lambda record: record.offset)
    for index, record in enumerate(ordered_records):
        if index + 1 < len(ordered_records):
            record.file_entry_total_size = ordered_records[index + 1].offset - record.offset
        else:
            record.file_entry_total_size = start_of_central_directory - record.offset
        if record.file_entry_total_size <= 0:
            raise ValueError("zip local file entries overlap or are not ordered contiguously")

    without_signature = [record for index, record in enumerate(records) if index != signature_indexes[0]]
    without_signature.sort(key=lambda record: record.offset)
    change_by_position: dict[int, int] = {}
    previous_file_entry_end = 0
    for record in without_signature:
        change = previous_file_entry_end - record.offset
        change_by_position[record.position] = change
        previous_file_entry_end = record.offset + record.file_entry_total_size + change

    digest = hashlib.sha512()
    digest.update(data[:start_of_local_file_headers])
    for record in without_signature:
        end = record.offset + record.file_entry_total_size
        if end > len(data):
            raise ValueError("zip local file entry extends beyond the archive")
        digest.update(data[record.offset:end])

    without_signature.sort(key=lambda record: record.position)
    for record in without_signature:
        position = record.position
        digest.update(data[position:position + 42])
        adjusted_offset = (read_u32(data, position + 42) + change_by_position[position]) & 0xFFFFFFFF
        digest.update(struct.pack("<I", adjusted_offset))
        digest.update(data[position + 46:position + record.header_size])

    end_of_central_directory = eocd["position"]
    digest.update(data[end_of_central_directory:end_of_central_directory + 8])
    digest.update(struct.pack("<H", (eocd["entries_disk"] - 1) & 0xFFFF))
    digest.update(struct.pack("<H", (eocd["entries_total"] - 1) & 0xFFFF))
    digest.update(struct.pack("<I", (eocd["cd_size"] - signature_record.header_size) & 0xFFFFFFFF))
    digest.update(struct.pack("<I", (eocd["cd_offset"] - signature_record.file_entry_total_size) & 0xFFFFFFFF))
    digest.update(data[end_of_central_directory + 20:])
    return base64.b64encode(digest.digest()).decode("ascii")


def parse_package(path: Path) -> PackageArtifact:
    if not path.name.endswith(".nupkg"):
        fail(f"not a versioned .nupkg file: {path}")
    match = PACKAGE_FILE_RE.match(path.name[:-len(".nupkg")])
    if not match:
        fail(f"not a versioned .nupkg file: {path}")
    package_id, version = match.groups()
    package_bytes = path.read_bytes()
    digest = hashlib.sha256(package_bytes).hexdigest()
    try:
        content_hash = nuget_content_hash(package_bytes)
    except ValueError as exc:
        fail(f"invalid local package zip {path}: {exc}")
    return PackageArtifact(path=path, package_id=package_id, version=version, sha256=digest, content_hash=content_hash)


def download_url(feed: FeedEndpoints, package: PackageArtifact) -> str:
    package_id = package.package_id.lower()
    version = package.version.lower()
    return f"{feed.package_base}/{package_id}/{version}/{package_id}.{version}.nupkg"


def probe_remote(feed: FeedEndpoints, package: PackageArtifact, api_key: str | None) -> tuple[str, str | None]:
    url = download_url(feed, package)
    try:
        remote_bytes = read_url(url, api_key, timeout=60.0)
    except urllib.error.HTTPError as exc:
        if exc.code == 404:
            return "missing", None
        return "error", f"HTTP {exc.code} while probing {url}"
    except RuntimeError as exc:
        return "error", str(exc)
    remote_sha = hashlib.sha256(remote_bytes).hexdigest()
    try:
        remote_content_hash = nuget_content_hash(remote_bytes)
    except ValueError as exc:
        return "error", f"invalid remote package zip at {url}: {exc}"
    if remote_content_hash == package.content_hash:
        return "identical", remote_content_hash
    return "different", f"contentHash={remote_content_hash}; sha256={remote_sha}"


def push_file(publish_url: str, path: Path, api_key: str | None, timeout: float) -> tuple[bool, int | None, str]:
    # The V3 publish contracts are multipart/form-data (the same shape sent by
    # dotnet nuget push); raw-binary PUT is only a legacy extension on some feeds.
    boundary = f"nuget-{uuid.uuid4().hex}"
    payload = path.read_bytes()
    data = (
        f"--{boundary}\r\n"
        f'Content-Disposition: form-data; name="package"; filename="{path.name}"\r\n'
        "Content-Type: application/octet-stream\r\n\r\n"
    ).encode("ascii") + payload + f"\r\n--{boundary}--\r\n".encode("ascii")
    try:
        push_request = request(
            publish_url,
            api_key,
            method="PUT",
            data=data,
            content_type=f"multipart/form-data; boundary={boundary}",
        )
        # nuget.org requires third-party push clients to declare protocol 4.1.0;
        # other feeds simply ignore the header.
        push_request.add_header("X-NuGet-Protocol-Version", "4.1.0")
        with urllib.request.urlopen(push_request, timeout=timeout) as response:
            return response.status in (200, 201, 202), response.status, f"HTTP {response.status}"
    except urllib.error.HTTPError as exc:
        detail = ""
        try:
            body = exc.read(512).decode("utf-8", errors="replace").strip()
            if body:
                detail = f" - {body}"
        except Exception:
            pass
        return False, exc.code, f"HTTP {exc.code}{detail}"
    except Exception as exc:
        return False, None, str(exc)


def matching_symbol_path(package: PackageArtifact) -> Path | None:
    symbol_path = package.path.with_suffix(".snupkg")
    return symbol_path if symbol_path.exists() else None


def sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write_manifest(path: Path, packages: list[PackageArtifact]) -> None:
    lines: list[str] = []
    for package in packages:
        lines.append(f"{package.sha256}  {package.path.name}")
        symbol_path = matching_symbol_path(package)
        if symbol_path is not None:
            lines.append(f"{sha256_file(symbol_path)}  {symbol_path.name}")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description="Hash-aware immutable NuGet push")
    parser.add_argument("--feed-url", required=True, help="feed root or .../v3/index.json")
    parser.add_argument("--api-key", default=os.environ.get("NUGET_PUSH_API_KEY"), help="API key for probe/push (or NUGET_PUSH_API_KEY)")
    parser.add_argument("--timeout", type=float, default=120.0, help="per-package push timeout seconds")
    parser.add_argument("--dry-run", action="store_true", help="probe and report without pushing")
    parser.add_argument("--hash-manifest", type=Path, help="write SHA256 manifest for local artifacts")
    parser.add_argument("packages", nargs="+", type=Path)
    args = parser.parse_args()

    packages = [parse_package(path) for path in args.packages]
    feed = resolve_feed(args.feed_url, args.api_key)

    states: list[tuple[PackageArtifact, str, str | None]] = []
    failures: list[str] = []
    for package in packages:
        state, detail = probe_remote(feed, package, args.api_key)
        states.append((package, state, detail))
        if state == "different":
            failures.append(
                f"{package.package_id} {package.version}: remote content differs "
                f"(local contentHash={package.content_hash}, remote {detail}, local sha256={package.sha256})"
            )
        elif state == "error":
            failures.append(f"{package.package_id} {package.version}: {detail}")

    if failures:
        print("REFUSED: same-version immutable-package violation or probe failure; nothing was pushed:", file=sys.stderr)
        for failure in failures:
            print(f"  - {failure}", file=sys.stderr)
        print("Publish a new prerelease/patch version; never overwrite an existing NuGet package version.", file=sys.stderr)
        return 2

    if args.hash_manifest:
        write_manifest(args.hash_manifest, packages)

    missing = [(package, detail) for package, state, detail in states if state == "missing"]
    identical = [(package, detail) for package, state, detail in states if state == "identical"]
    for package, _ in identical:
        print(f"identical: {package.package_id} {package.version} already present; skipping")
    symbol_count = sum(1 for package, _, _ in states if matching_symbol_path(package) is not None)
    if args.dry_run:
        for package, _ in missing:
            print(f"missing: {package.package_id} {package.version} would be pushed")
        if symbol_count:
            print(f"symbols: {symbol_count} companion .snupkg artifacts would be published when the feed exposes SymbolPackagePublish")
        print(f"dry-run: {len(identical)} identical, {len(missing)} missing")
        return 0

    pushed = 0
    symbols_pushed = 0
    symbols_already_present = 0
    push_failures: list[str] = []
    for package, state, _ in states:
        main_ok = True
        if state == "missing":
            main_ok, _, detail = push_file(feed.publish, package.path, args.api_key, args.timeout)
            if main_ok:
                pushed += 1
                print(f"pushed: {package.package_id} {package.version}")
            else:
                push_failures.append(f"{package.package_id} {package.version}: {detail}")
                print(f"FAIL push: {package.package_id} {package.version}: {detail}", file=sys.stderr)

        symbol_path = matching_symbol_path(package)
        if symbol_path is None:
            continue
        if feed.symbol_publish is None:
            print(f"warning: {symbol_path.name} exists but the feed exposes no SymbolPackagePublish resource; symbols not pushed", file=sys.stderr)
            continue
        if not main_ok:
            print(f"warning: skipping {symbol_path.name} because its package did not publish", file=sys.stderr)
            continue

        symbol_ok, symbol_status, symbol_detail = push_file(feed.symbol_publish, symbol_path, args.api_key, args.timeout)
        if symbol_ok:
            symbols_pushed += 1
            print(f"pushed symbols: {package.package_id} {package.version}")
        elif symbol_status == 409:
            # Symbol packages cannot be hash-probed through PackageBaseAddress: feeds store
            # them for symbol-server extraction rather than as flat-container content. A 409
            # is therefore accepted only after the corresponding .nupkg identity was proven
            # content-identical or just uploaded from this same deterministic wave.
            symbols_already_present += 1
            print(f"symbols already present: {package.package_id} {package.version}; accepting duplicate after package-lineage verification")
        else:
            push_failures.append(f"{package.package_id} {package.version} symbols: {symbol_detail}")
            print(f"FAIL symbol push: {package.package_id} {package.version}: {symbol_detail}", file=sys.stderr)

    print(f"=== immutable push: {pushed} pushed, {len(identical)} identical, {symbols_pushed} symbols pushed, {symbols_already_present} symbols already present, {len(push_failures)} failed ===")
    if push_failures:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
