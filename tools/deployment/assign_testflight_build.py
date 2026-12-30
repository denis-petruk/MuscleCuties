#!/usr/bin/env python3
"""Verify a freshly uploaded TestFlight build is available internally.

Resolve the app and wait for App Store Connect to mark the build VALID.
Internal groups receive builds automatically. This tool never assigns external
groups or submits Beta App Review. Unspecified distribution defaults to verified
internal groups only; an explicit name must match a verified internal group.
"""

import argparse
import base64
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

DEFAULT_API_BASE = "https://api.appstoreconnect.apple.com"
DEFAULT_BUNDLE_ID = "com.musclecuties.app"
TOKEN_LIFETIME_SECONDS = 1_200
# App Store Connect lists a build as VALID before the beta-group relationship store accepts its
# id: the assign POST then answers 404 "no resource of type 'builds'" for a while. Seen on
# 2026-12-10, seconds after processing finished, while the run before assigned the same way. The
# window is retried with a fresh token; every other status is final.
DEFAULT_ASSIGN_RETRY_SECONDS = 900
ASSIGN_RETRY_STATUSES = frozenset({404, 500, 502, 503, 504})


class ApiError(RuntimeError):
    """An App Store Connect response outside the 2xx range."""

    def __init__(self, status, body):
        """Keep the status available so callers can treat 409 as already-assigned."""
        self.status = status
        super().__init__(f"App Store Connect returned {status}: {body}")


def b64url(raw):
    """Encode bytes as unpadded base64url, the JWT segment encoding."""
    return base64.urlsafe_b64encode(raw).rstrip(b"=").decode("ascii")


def der_length(data, offset):
    """Read a DER length at offset and return (length, index of the first value byte)."""
    first = data[offset]
    if first < 0x80:
        return first, offset + 1
    count = first & 0x7F
    if count == 0 or count > 4:
        raise ValueError("unsupported DER length encoding")
    value = int.from_bytes(data[offset + 1:offset + 1 + count], "big")
    return value, offset + 1 + count


def der_to_raw(signature):
    """Convert an openssl DER ECDSA signature into the fixed-width r||s pair JWT expects."""
    if not signature or signature[0] != 0x30:
        raise ValueError("not a DER sequence")
    length, offset = der_length(signature, 1)
    end = offset + length
    if end != len(signature):
        raise ValueError("DER sequence length does not match the signature")
    parts = []
    for _ in range(2):
        if offset >= end or signature[offset] != 0x02:
            raise ValueError("expected a DER integer")
        integer_length, offset = der_length(signature, offset + 1)
        integer = int.from_bytes(signature[offset:offset + integer_length], "big")
        parts.append(integer.to_bytes(32, "big"))
        offset += integer_length
    if offset != end:
        raise ValueError("trailing bytes after the DER signature")
    return parts[0] + parts[1]


def make_token(key_path, key_id, issuer, lifetime=TOKEN_LIFETIME_SECONDS):
    """Create the short-lived ES256 bearer token App Store Connect requires."""
    now = int(time.time())
    header = {"alg": "ES256", "kid": key_id, "typ": "JWT"}
    payload = {"iss": issuer, "iat": now, "exp": now + lifetime, "aud": "appstoreconnect-v1"}
    signing_input = ".".join((
        b64url(json.dumps(header, separators=(",", ":")).encode("utf-8")),
        b64url(json.dumps(payload, separators=(",", ":")).encode("utf-8")),
    ))
    signature = subprocess.run(
        ["openssl", "dgst", "-sha256", "-sign", key_path, "-binary"],
        input=signing_input.encode("ascii"),
        check=True,
        capture_output=True,
    ).stdout
    return f"{signing_input}.{b64url(der_to_raw(signature))}"


def api_request(base, token, method, path, query=None, body=None):
    """Call one App Store Connect endpoint and return (status, decoded JSON or None)."""
    url = base + path
    if query:
        url += "?" + urllib.parse.urlencode(query)
    data = None if body is None else json.dumps(body).encode("utf-8")
    request = urllib.request.Request(url, data=data, method=method)
    request.add_header("Authorization", f"Bearer {token}")
    request.add_header("Accept", "application/json")
    if data is not None:
        request.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            raw = response.read()
            return response.status, json.loads(raw) if raw else None
    except urllib.error.HTTPError as error:
        detail = error.read().decode("utf-8", "replace")
        raise ApiError(error.code, detail) from error


def resolve_app_id(base, token, bundle_id):
    """Return the App Store Connect app id for the bundle identifier."""
    _, payload = api_request(
        base, token, "GET", "/v1/apps",
        query={"filter[bundleId]": bundle_id, "limit": "1"},
    )
    data = (payload or {}).get("data", [])
    if not data:
        raise SystemExit(f"no App Store Connect app found for bundle id {bundle_id}")
    return data[0]["id"]


def list_groups(base, token, app_id):
    """Return every beta group of the app with its name and internal flag."""
    _, payload = api_request(
        base, token, "GET", "/v1/betaGroups",
        query={"filter[app]": app_id, "fields[betaGroups]": "name,isInternalGroup,hasAccessToAllBuilds", "limit": "200"},
    )
    if (payload or {}).get("links", {}).get("next"):
        raise SystemExit("beta group list is incomplete; cannot verify internal-only distribution")
    data = (payload or {}).get("data")
    if not isinstance(data, list):
        raise SystemExit("invalid beta group response")
    return data


def choose_groups(groups, name):
    """Select only verified internal groups; any explicit external/unknown name fails closed."""
    if any(g.get("attributes", {}).get("isInternalGroup") is not True
           and g.get("attributes", {}).get("isInternalGroup") is not False for g in groups):
        raise SystemExit("unknown beta group type; cannot verify internal-only distribution")
    internal = [g for g in groups if g.get("attributes", {}).get("isInternalGroup") is True]
    if name is None:
        name = "internal-only"
    if not isinstance(name, str) or not name.strip():
        raise SystemExit("TESTFLIGHT_GROUP must be internal-only or one verified internal group")
    wanted = name.strip().casefold()
    if wanted == "internal-only":
        selected = internal
    else:
        selected = [g for g in internal if g.get("attributes", {}).get("name", "").strip().casefold() == wanted]
        if len(selected) != 1:
            raise SystemExit("TESTFLIGHT_GROUP does not uniquely identify a verified internal group")
    if not selected:
        raise SystemExit("internal-only requires at least one verified internal beta group")
    return selected


def wait_for_build(base, token_provider, app_id, build_number, timeout_seconds, poll_seconds):
    """Poll until the uploaded build number is VALID and return its App Store Connect id.

    The token provider is called on every poll because processing can outlive the 20-minute
    lifetime of a single App Store Connect token.
    """
    deadline = time.monotonic() + timeout_seconds
    while time.monotonic() < deadline:
        _, payload = api_request(
            base, token_provider(), "GET", "/v1/builds",
            query={
                "filter[app]": app_id,
                "filter[version]": build_number,
                "sort": "-uploadedDate",
                "limit": "2",
            },
        )
        data = (payload or {}).get("data")
        if not isinstance(data, list) or len(data) > 1 or (payload or {}).get("links", {}).get("next"):
            raise SystemExit("build lookup is ambiguous or incomplete")
        if data:
            build = data[0]
            attributes = build.get("attributes", {})
            if attributes.get("version") != build_number or not build.get("id"):
                raise SystemExit("build identity does not match the requested build number")
            state = attributes.get("processingState")
            if state == "VALID":
                return build["id"]
            if state in ("FAILED", "INVALID"):
                raise SystemExit(f"App Store Connect rejected build {build_number} with state {state}")
            print(f"build {build_number} is {state}; waiting", flush=True)
        else:
            print(f"build {build_number} is not visible yet; waiting", flush=True)
        time.sleep(poll_seconds)
    raise SystemExit(f"timed out after {timeout_seconds}s waiting for build {build_number} to process")


def read_build_group_ids(base, token, build_id, groups):
    """Read the documented group-to-build resource IDs for every known group."""
    observed = set()
    for group in groups:
        group_id = group.get("id")
        if not isinstance(group_id, str) or not group_id:
            raise SystemExit("invalid beta group identifier")
        _, payload = api_request(
            base, token, "GET",
            f"/v1/betaGroups/{urllib.parse.quote(group_id, safe='')}/relationships/builds",
            query={"limit": "200"},
        )
        if (payload or {}).get("links", {}).get("next"):
            raise SystemExit("group build relationships are incomplete")
        data = (payload or {}).get("data")
        if not isinstance(data, list) or any(
            not isinstance(row, dict) or row.get("type") != "builds"
            or not isinstance(row.get("id"), str) or not row["id"] for row in data
        ):
            raise SystemExit("invalid group build relationship response")
        if any(row["id"] == build_id for row in data):
            observed.add(group_id)
    return observed


def assign_build(base, token_provider, groups, build_id, retry_seconds=DEFAULT_ASSIGN_RETRY_SECONDS,
                 poll_seconds=20, sleep=time.sleep, now=time.monotonic, app_id=None):
    """Read back actual internal-only availability; never send an assignment mutation."""
    if not groups or any(g.get("attributes", {}).get("isInternalGroup") is not True for g in groups):
        raise SystemExit("only verified internal groups are permitted; no group assignment performed")
    if not app_id:
        raise SystemExit("app identity required for fresh group verification")
    selected = {g["id"] for g in groups}
    deadline = now() + retry_seconds
    while True:
        try:
            token = token_provider()
            verified_groups = list_groups(base, token, app_id)
            if any(g.get("attributes", {}).get("isInternalGroup") is not True
                   and g.get("attributes", {}).get("isInternalGroup") is not False for g in verified_groups):
                raise SystemExit("unknown beta group type; cannot verify distribution")
            allowed = {g["id"] for g in verified_groups if g.get("attributes", {}).get("isInternalGroup") is True}
            if not selected <= allowed:
                raise SystemExit("selected group is not verified internal")
            observed = read_build_group_ids(base, token, build_id, verified_groups)
        except ApiError as error:
            if error.status != 404 and not 500 <= error.status < 600:
                raise
        else:
            if observed - allowed:
                raise SystemExit("build has external or unknown group relationships; stopping")
            if selected <= observed:
                print(f"verified build relationship to {len(selected)} internal group(s); no assignment performed", flush=True)
                return 0
        remaining = deadline - now()
        if remaining <= 0:
            raise SystemExit("internal build relationship not verified; manual access or processing may be pending")
        sleep(min(poll_seconds, remaining))


def submit_for_beta_review(base, token, build_id):
    """Retain a fail-closed entry point for callers of the former external distribution path."""
    raise SystemExit("external Beta App Review is disabled; internal distribution only")


def parse_args(argv=None):
    """Read the API key, build number and optional target group from flags or environment."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--key", default=os.environ.get("ASC_API_KEY_PATH"), help="path to the AuthKey .p8")
    parser.add_argument("--key-id", default=os.environ.get("ASC_API_KEY_ID"))
    parser.add_argument("--issuer", default=os.environ.get("ASC_API_ISSUER_ID"))
    parser.add_argument("--build-number", default=os.environ.get("BUILD_NUMBER"))
    parser.add_argument("--group", default="internal-only", help="internal-only or one verified internal group")
    parser.add_argument("--bundle-id", default=DEFAULT_BUNDLE_ID)
    parser.add_argument("--api-base", default=DEFAULT_API_BASE)
    parser.add_argument("--timeout-seconds", type=int, default=1_800)
    parser.add_argument("--poll-seconds", type=int, default=20)
    parser.add_argument(
        "--assign-retry-seconds", type=int, default=DEFAULT_ASSIGN_RETRY_SECONDS,
        help=(
            "seconds to retry incomplete internal build relationship readback "
            f"(default {DEFAULT_ASSIGN_RETRY_SECONDS})"
        ),
    )
    return parser.parse_args(argv)


def main(argv=None):
    """Resolve the app, wait for the build to process, and assign it to its testers."""
    args = parse_args(argv)
    missing = [name for name in ("key", "key_id", "issuer", "build_number") if not getattr(args, name)]
    if missing:
        raise SystemExit(f"missing required input: {', '.join('--' + name.replace('_', '-') for name in missing)}")
    if args.timeout_seconds <= 0:
        raise SystemExit("--timeout-seconds must be positive")
    if args.poll_seconds <= 0:
        raise SystemExit("--poll-seconds must be positive")
    def token_provider():
        """Mint a fresh short-lived token for each App Store Connect call that may wait."""
        return make_token(args.key, args.key_id, args.issuer)

    token = token_provider()
    app_id = resolve_app_id(args.api_base, token, args.bundle_id)
    groups = list_groups(args.api_base, token, app_id)
    selected = choose_groups(groups, args.group)
    build_id = wait_for_build(
        args.api_base, token_provider, app_id, args.build_number, args.timeout_seconds, args.poll_seconds
    )
    assigned = assign_build(
        args.api_base, token_provider, selected, build_id,
        retry_seconds=args.assign_retry_seconds, poll_seconds=args.poll_seconds, app_id=app_id,
    )
    internal = sum(1 for group in selected if group.get("attributes", {}).get("isInternalGroup"))
    external = len(selected) - internal
    if external or assigned:
        raise SystemExit("unexpected external assignment; internal distribution only")
    print(
        f"build {args.build_number} is available to {len(selected)} tester group(s): "
        f"{internal} internal relationship(s) verified; no external assignments made",
        flush=True,
    )


if __name__ == "__main__":
    main()
