#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Offline signing of an independently verified Squadock beta release descriptor.
No network, no key creation, no release upload, no installer execution."""
import argparse
import datetime as dt
import getpass
import hashlib
import hmac
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile

REPOSITORY = "RaNd250/squadock"
OPENSSL = "/usr/bin/openssl"
MAX_INSTALLER_BYTES = 512 * 1024 * 1024
MAX_DESCRIPTOR_BYTES = 8192
MAX_INVENTORY_BYTES = 1024 * 1024
MAX_INVENTORY_FILES = 4096
MAX_BUILD_INFO_BYTES = 16384
HELPER_PROTOCOL = 2
HELPER_VERSION = "2.0.0.0"
UTC = dt.timezone.utc
DESCRIPTOR_FIELDS = {"repository", "channel", "platform", "architecture", "version", "tag",
                     "release_id", "source_commit", "asset", "url", "size", "sha256", "payload_closure_sha256", "helper_protocol", "helper_bundle_sha256"}
HEX64 = re.compile(r"[0-9a-f]{64}\Z")
HEX40 = re.compile(r"[0-9a-f]{40}\Z")
VERSION = re.compile(r"([0-9]{4})\.([1-9]|1[0-2])\.(0|[1-9][0-9]{0,2})\.0\Z")


def canonical_version(value):
    match = VERSION.fullmatch(value) if isinstance(value, str) else None
    if not match or int(match[1]) < 2000:
        raise ValueError("Invalid canonical Squadock version.")
    return tuple(map(int, match.groups())) + (0,)


def positive_integer(value):
    return type(value) is int and 0 < value <= 2**63 - 1


def strict_dict(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate descriptor field.")
        result[key] = value
    return result


def read_descriptor(path):
    fd, _ = open_regular(path)
    with os.fdopen(fd, "rb") as handle:
        data = handle.read(MAX_DESCRIPTOR_BYTES + 1)
    if len(data) > MAX_DESCRIPTOR_BYTES:
        raise ValueError("Descriptor exceeds size limit.")
    value = json.loads(data.decode("utf-8"), object_pairs_hook=strict_dict)
    if not isinstance(value, dict) or set(value) != DESCRIPTOR_FIELDS:
        raise ValueError("Descriptor must contain exactly the documented fields.")
    return value


def parse_utc(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z", value):
        raise ValueError("Timestamp must be exact UTC yyyy-MM-ddTHH:mm:ssZ.")
    return dt.datetime.strptime(value, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=UTC)


def verify_descriptor(descriptor, previous_version, previous_serial, serial, issued, expires, now):
    if set(descriptor) != DESCRIPTOR_FIELDS:
        raise ValueError("Unexpected or missing descriptor fields.")
    expected_scope = {"repository": REPOSITORY, "channel": "beta", "platform": "windows", "architecture": "x64"}
    if any(descriptor[k] != v for k, v in expected_scope.items()):
        raise ValueError("Invalid release scope.")
    version = descriptor["version"]
    if canonical_version(version) <= canonical_version(previous_version):
        raise ValueError("Release version is not newer than the trusted release ledger.")
    tag = descriptor["tag"]
    if not isinstance(tag, str) or not re.fullmatch(re.escape("v" + version + "-beta.") + r"[1-9][0-9]{0,5}", tag):
        raise ValueError("Invalid canonical beta tag.")
    if (not positive_integer(descriptor["release_id"]) or not positive_integer(serial)
            or type(previous_serial) is not int or previous_serial < 0 or serial <= previous_serial):
        raise ValueError("Release or serial is not a valid new ledger entry.")
    commit = descriptor["source_commit"]
    if not isinstance(commit, str) or not HEX40.fullmatch(commit) or commit == "0" * 40:
        raise ValueError("Invalid full source commit.")
    asset = f"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe"
    url = f"https://github.com/{REPOSITORY}/releases/download/{tag}/{asset}"
    digest = descriptor["sha256"]
    closure = descriptor["payload_closure_sha256"]
    helper_protocol = descriptor["helper_protocol"]
    helper_closure = descriptor["helper_bundle_sha256"]
    if (type(helper_protocol) is not int or helper_protocol != HELPER_PROTOCOL or
            not isinstance(helper_closure, str) or not HEX64.fullmatch(helper_closure) or helper_closure == "0" * 64):
        raise ValueError("Invalid signed protected helper protocol or bundle digest.")
    if (not isinstance(closure, str) or not HEX64.fullmatch(closure)):
        raise ValueError("Invalid managed payload closure digest in descriptor.")
    if (descriptor["asset"] != asset or descriptor["url"] != url or not positive_integer(descriptor["size"])
            or descriptor["size"] > MAX_INSTALLER_BYTES or not isinstance(digest, str) or not HEX64.fullmatch(digest)):
        raise ValueError("Invalid installer metadata in descriptor.")
    start, end = parse_utc(issued), parse_utc(expires)
    if start > now or end <= now or end <= start or end - start > dt.timedelta(days=180):
        raise ValueError("Invalid signed validity interval (maximum 180 days).")
    manifest = dict(schema=2, **descriptor, serial=serial, issued_utc=issued, expires_utc=expires)
    return json.dumps(manifest, separators=(",", ":"), ensure_ascii=True).encode("ascii")


def open_regular(path):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    try:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode):
            raise ValueError("Expected a regular file, not a symlink or special file.")
        return fd, info
    except BaseException:
        os.close(fd)
        raise


def read_bounded_regular(path, cap):
    fd, before = open_regular(path)
    with os.fdopen(fd, "rb") as handle:
        if before.st_size < 1 or before.st_size > cap:
            raise ValueError("Invalid local provenance file bounds.")
        data = handle.read(cap + 1)
        after = os.fstat(handle.fileno())
    if (len(data) != before.st_size or len(data) > cap or before.st_size != after.st_size
            or before.st_mtime_ns != after.st_mtime_ns or before.st_ctime_ns != after.st_ctime_ns):
        raise ValueError("Local provenance file changed while reading.")
    return data


def verify_inventory(inventory_path, build_info_path, inventory_name, info_name, expected_digest):
    """Verify canonical exact CI inventory and hashed build info. Caller must
    independently establish their link to reviewed installer or fixed helper CI artifact."""
    if inventory_path.name != inventory_name or build_info_path.name != info_name:
        raise ValueError("Use exact canonical CI inventory and build info filenames.")
    raw = read_bounded_regular(inventory_path, MAX_INVENTORY_BYTES)
    if not hmac.compare_digest(hashlib.sha256(raw).hexdigest(), expected_digest):
        raise ValueError("CI inventory differs from the trusted bundle digest.")
    text = raw.decode("ascii", errors="strict")
    if not text.endswith("\n") or "\r" in text:
        raise ValueError("CI inventory requires canonical ASCII LF lines.")
    lines = text[:-1].split("\n")
    if not 1 <= len(lines) <= MAX_INVENTORY_FILES:
        raise ValueError("Invalid CI inventory entry count.")
    entries = {}
    insensitive_names = set()
    previous = None
    reserved = re.compile(r"(?i)^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)")
    for line in lines:
        match = re.fullmatch(r"([0-9a-f]{64})  ([ -~]+)", line)
        if not match:
            raise ValueError("Invalid CI inventory entry.")
        digest, name = match.groups()
        components = name.split("/")
        if (len(name) > 240 or any(not re.fullmatch(r"[A-Za-z0-9._+\-]+", part) or part in (".", "..") or part.endswith(".")
                or reserved.match(part) for part in components)
                or name.upper() in ("PACKAGE-FILES.SHA256", "HELPER-FILES.SHA256") or re.fullmatch(r"(?i)unins[0-9]{3}\.(?:exe|dat|msg)", name)
                or name.upper() in insensitive_names or (previous is not None and name <= previous)):
            raise ValueError("Invalid, duplicate, excluded or non-ordinal CI inventory path.")
        previous = name
        insensitive_names.add(name.upper())
        entries[name] = digest
    build_info = read_bounded_regular(build_info_path, MAX_BUILD_INFO_BYTES)
    if info_name not in entries or not hmac.compare_digest(hashlib.sha256(build_info).hexdigest(), entries[info_name]):
        raise ValueError("Build info is absent from or differs from CI inventory.")
    return entries, build_info.decode("utf-8-sig", errors="strict").splitlines()


def require_build_field(fields, name, value=None, pattern=None):
    matching = [line for line in fields if re.match(r"^\s*" + name + r"\s*:", line, re.IGNORECASE)]
    if value is not None and matching != [name + ": " + value]:
        raise ValueError("CI build info differs from trusted build identity.")
    if pattern is not None and (len(matching) != 1 or not re.fullmatch(re.escape(name + ": ") + pattern, matching[0])):
        raise ValueError("Invalid CI build identity field.")


def verify_payload_inventory(inventory_path, build_info_path, descriptor):
    _, fields = verify_inventory(inventory_path, build_info_path, "PACKAGE-FILES.SHA256", "BUILD-INFO.txt", descriptor["payload_closure_sha256"])
    require_build_field(fields, "Version", descriptor["version"])
    require_build_field(fields, "Commit", descriptor["source_commit"])


def verify_helper_inventory(inventory_path, build_info_path, descriptor, expected_protocol, expected_bundle_digest):
    if (type(expected_protocol) is not int or expected_protocol != HELPER_PROTOCOL or
            expected_protocol != descriptor["helper_protocol"] or not isinstance(expected_bundle_digest, str) or
            not HEX64.fullmatch(expected_bundle_digest) or expected_bundle_digest == "0" * 64 or
            not hmac.compare_digest(expected_bundle_digest, descriptor["helper_bundle_sha256"])):
        raise ValueError("Protected helper does not match independently enrolled ledger pin/protocol; manual rotation required.")
    entries, fields = verify_inventory(inventory_path, build_info_path, "HELPER-FILES.SHA256", "HELPER-BUILD-INFO.txt", expected_bundle_digest)
    if "Squadock.UpdateHelper.exe" not in entries:
        raise ValueError("Reviewed fixed helper executable missing from helper inventory.")
    require_build_field(fields, "Protocol", str(expected_protocol))
    require_build_field(fields, "Version", HELPER_VERSION)
    # The intentionally disabled CI QA helper must never be sealed into an
    # immutable production beta manifest, even with a matching supplied ledger
    # digest. Capability metadata is necessary but never execution authority.
    if not fields or fields[0] != "Squadock.UpdateHelper — PROTECTED UPDATE HELPER":
        raise ValueError("Fixed helper artifact is not a reviewed production-capable helper.")
    require_build_field(fields, "ExecutionEnabled", "true")
    # Helper commit is intentionally independent of the app release commit. The
    # exact independently reviewed helper bundle digest binds it to the ledger.
    require_build_field(fields, "Commit", pattern=r"(?!0{40}$)[0-9a-f]{40}")


def verify_installer(path, descriptor):
    if path.name != descriptor["asset"]:
        raise ValueError("Installer filename is not canonical.")
    fd, before = open_regular(path)
    with os.fdopen(fd, "rb") as handle:
        if before.st_size != descriptor["size"]:
            raise ValueError("Installer size differs from release descriptor.")
        digest = hashlib.sha256()
        count = 0
        while chunk := handle.read(64 * 1024):
            count += len(chunk)
            if count > descriptor["size"]:
                raise ValueError("Installer changed while hashing.")
            digest.update(chunk)
        after = os.fstat(handle.fileno())
    if (count != descriptor["size"] or before.st_size != after.st_size
            or before.st_mtime_ns != after.st_mtime_ns or before.st_ctime_ns != after.st_ctime_ns
            or not hmac.compare_digest(digest.hexdigest(), descriptor["sha256"])):
        raise ValueError("Installer bytes differ from release descriptor.")


def run_openssl(arguments, *, key_fd=None, passphrase=None):
    """Never print private-key details, command args, passphrases or stderr."""
    info = os.stat(OPENSSL)
    if info.st_uid != 0 or info.st_mode & 0o022 or not stat.S_ISREG(info.st_mode):
        raise RuntimeError("OpenSSL binary is not trusted by filesystem ownership.")
    result = subprocess.run([OPENSSL, *arguments], input=passphrase if passphrase is not None else b"\n",
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False,
                            pass_fds=() if key_fd is None else (key_fd,), timeout=60)
    if result.returncode:
        raise RuntimeError("OpenSSL operation failed; verify key format and passphrase offline.")
    return result.stdout


def sign_release(*, descriptor, installer, payload_inventory, build_info, helper_inventory, helper_build_info,
                 expected_helper_protocol, expected_helper_bundle_digest, private_key, expected_fingerprint, previous_version,
                 previous_serial, serial, issued, expires, output, passphrase=None, now=None):
    """Owner-operated offline workflow. Expected fingerprint and ledger are trusted inputs."""
    if not sys.platform.startswith("linux") or not hasattr(os, "O_NOFOLLOW"):
        raise RuntimeError("Run signing on the protected offline Linux workstation.")
    if not isinstance(expected_fingerprint, str) or not HEX64.fullmatch(expected_fingerprint):
        raise ValueError("Expected pinned SPKI fingerprint must be 64 lowercase hex characters.")
    manifest = verify_descriptor(descriptor, previous_version, previous_serial, serial,
                                 issued, expires, now or dt.datetime.now(UTC))
    verify_payload_inventory(payload_inventory, build_info, descriptor)
    verify_helper_inventory(helper_inventory, helper_build_info, descriptor, expected_helper_protocol, expected_helper_bundle_digest)
    verify_installer(installer, descriptor)
    if output.exists() or output.is_symlink():
        raise ValueError("Output directory must not already exist.")
    key_fd, key_info = open_regular(private_key)
    try:
        if key_info.st_uid != os.getuid() or key_info.st_mode & 0o077 or key_info.st_nlink != 1:
            raise ValueError("Private key must be owner-only, regular, singly linked and owned by the operator.")
        # Pass the already-open key handle, not a mutable path, to the trusted process.
        key_path = f"/proc/self/fd/{key_fd}"
        spki = run_openssl(["pkey", "-in", key_path, "-passin", "stdin", "-pubout", "-outform", "DER"],
                           key_fd=key_fd, passphrase=passphrase)
        fingerprint = hashlib.sha256(spki).hexdigest()
        if not hmac.compare_digest(fingerprint, expected_fingerprint):
            raise ValueError("Private key does not match the independently enrolled public fingerprint.")
        with tempfile.TemporaryDirectory(prefix="squadock-beta-sign-") as temp:
            temp = Path(temp)
            public = temp / "public.der"
            public.write_bytes(spki)
            details = run_openssl(["rsa", "-pubin", "-inform", "DER", "-in", str(public), "-text", "-noout"])
            bits = re.search(rb"Public-Key: \(([0-9]+) bit\)", details)
            if not bits or not 3072 <= int(bits[1]) <= 8192:
                raise ValueError("Pinned beta signing key must be RSA 3072–8192 bits.")
            manifest_file = temp / "manifest.json"
            manifest_file.write_bytes(manifest)
            signature = run_openssl(["dgst", "-sha256", "-sign", key_path, "-passin", "stdin",
                                     "-sigopt", "rsa_padding_mode:pss", "-sigopt", "rsa_pss_saltlen:32", str(manifest_file)],
                                    key_fd=key_fd, passphrase=passphrase)
            if len(signature) != (int(bits[1]) + 7) // 8 or len(signature) > 1024:
                raise ValueError("Invalid signature length.")
            sig_file = temp / "manifest.sig"
            sig_file.write_bytes(signature)
            run_openssl(["dgst", "-sha256", "-verify", str(public), "-keyform", "DER", "-signature", str(sig_file),
                         "-sigopt", "rsa_padding_mode:pss", "-sigopt", "rsa_pss_saltlen:32", str(manifest_file)])
        # No overwrite; output includes public data only. Private key never copied.
        output.mkdir(mode=0o700)
        prefix = descriptor["asset"].removesuffix("-Setup.exe")
        outputs = {prefix + ".update.json": manifest, prefix + ".update.sig": signature,
                   "beta-release-key.spki.der": spki, "beta-release-key.spki.sha256": (fingerprint + "\n").encode("ascii")}
        try:
            for name, value in outputs.items():
                with (output / name).open("xb") as handle:
                    handle.write(value)
        except BaseException:
            # Keep any partial directory visibly incomplete rather than deleting an
            # externally changed path; never allow a later run to overwrite it.
            raise RuntimeError("Signing output incomplete; discard the fresh output directory and retry offline.") from None
        return fingerprint
    finally:
        os.close(key_fd)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("descriptor", "installer", "payload-inventory", "build-info", "helper-inventory", "helper-build-info", "private-key", "output"):
        parser.add_argument("--" + name, type=Path, required=True)
    for name in ("expected-key-fingerprint", "expected-helper-bundle-sha256", "previous-version", "issued-utc", "expires-utc"):
        parser.add_argument("--" + name, required=True)
    for name in ("previous-serial", "serial", "expected-helper-protocol"):
        parser.add_argument("--" + name, type=int, required=True)
    parser.add_argument("--prompt-passphrase", action="store_true", help="Read encrypted key passphrase from the local terminal, never argv/env/logs.")
    args = parser.parse_args(argv)
    try:
        passphrase = None
        if args.prompt_passphrase:
            if not sys.stdin.isatty() or not sys.stderr.isatty():
                raise ValueError("Encrypted key prompt requires a local interactive terminal.")
            passphrase = (getpass.getpass("Offline private key passphrase: ") + "\n").encode("utf-8")
        fingerprint = sign_release(descriptor=read_descriptor(args.descriptor), installer=args.installer,
                                   payload_inventory=args.payload_inventory, build_info=args.build_info,
                                   helper_inventory=args.helper_inventory, helper_build_info=args.helper_build_info,
                                   expected_helper_protocol=args.expected_helper_protocol, expected_helper_bundle_digest=args.expected_helper_bundle_sha256,
                                   private_key=args.private_key, expected_fingerprint=args.expected_key_fingerprint,
                                   previous_version=args.previous_version, previous_serial=args.previous_serial,
                                   serial=args.serial, issued=args.issued_utc, expires=args.expires_utc,
                                   output=args.output, passphrase=passphrase)
        print("Signed and locally verified exact release manifest. Public SPKI SHA-256: " + fingerprint)
        print("Public artifacts created; no release was uploaded or installed.")
        return 0
    except (ValueError, RuntimeError) as error:
        # Controlled messages only; JSON decode errors may contain input context.
        print("Signing refused: invalid descriptor or local verification failed." if isinstance(error, json.JSONDecodeError)
              else "Signing refused: " + str(error), file=sys.stderr)
        return 1
    except (OSError, UnicodeError, subprocess.SubprocessError):
        print("Signing refused: local file or cryptographic operation failed.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
