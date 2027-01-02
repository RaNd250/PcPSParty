#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Offline signing-tool test with ephemeral keys only; no external service."""
import datetime as dt
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("sign_beta", Path(__file__).with_name("sign-beta-manifest.py"))
signer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(signer)


class SigningTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.root = tempfile.TemporaryDirectory(prefix="squadock-fixture-key-")
        cls.base = Path(cls.root.name)
        cls.key = cls.base / "fixture.pem"
        # Ephemeral test key only, removed with the temporary directory.
        subprocess.run([signer.OPENSSL, "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:3072", "-out", str(cls.key)],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        cls.key.chmod(0o600)
        cls.spki = subprocess.check_output([signer.OPENSSL, "pkey", "-in", str(cls.key), "-pubout", "-outform", "DER"])
        cls.fingerprint = hashlib.sha256(cls.spki).hexdigest()
        cls.version = "2027.1.12.0"
        cls.asset = f"Squadock-{cls.version}-Windows-x64-UNSIGNED-BETA-Setup.exe"
        cls.tag = "v2027.1.12.0-beta.6"
        cls.installer = cls.base / cls.asset
        cls.installer.write_bytes(b"not a real installer; fixture contents only")
        cls.build_info = cls.base / "BUILD-INFO.txt"
        cls.build_info.write_text("Squadock.Windows — UNSIGNED PUBLIC BETA\nVersion: " + cls.version + "\nCommit: 0123456789abcdef0123456789abcdef01234567\n", encoding="utf-8")
        cls.inventory = cls.base / "PACKAGE-FILES.SHA256"
        cls.inventory.write_bytes((hashlib.sha256(cls.build_info.read_bytes()).hexdigest() + "  BUILD-INFO.txt\n" + "a" * 64 + "  Squadock.Windows.exe\n").encode("ascii"))
        cls.helper_build_info = cls.base / "HELPER-BUILD-INFO.txt"
        cls.helper_build_info.write_text("Squadock.UpdateHelper — PROTECTED UPDATE HELPER\nProtocol: 2\nVersion: 2.0.0.0\nCommit: abcdef0123456789abcdef0123456789abcdef01\nExecutionEnabled: true\n", encoding="utf-8")
        cls.helper_inventory = cls.base / "HELPER-FILES.SHA256"
        cls.helper_inventory.write_bytes((hashlib.sha256(cls.helper_build_info.read_bytes()).hexdigest() + "  HELPER-BUILD-INFO.txt\n" + "b" * 64 + "  Squadock.UpdateHelper.exe\n").encode("ascii"))
        cls.helper_digest = hashlib.sha256(cls.helper_inventory.read_bytes()).hexdigest()
        cls.descriptor = {"repository": signer.REPOSITORY, "channel": "beta", "platform": "windows", "architecture": "x64",
                          "version": cls.version, "tag": cls.tag, "release_id": 123,
                          "source_commit": "0123456789abcdef0123456789abcdef01234567", "asset": cls.asset,
                          "url": f"https://github.com/{signer.REPOSITORY}/releases/download/{cls.tag}/{cls.asset}",
                          "size": cls.installer.stat().st_size, "sha256": hashlib.sha256(cls.installer.read_bytes()).hexdigest(),
                          "payload_closure_sha256": hashlib.sha256(cls.inventory.read_bytes()).hexdigest(),
                          "helper_protocol": 2, "helper_bundle_sha256": cls.helper_digest}

    @classmethod
    def tearDownClass(cls):
        cls.root.cleanup()

    def sign(self, output, **kwargs):
        options = dict(descriptor=self.descriptor.copy(), installer=self.installer, payload_inventory=self.inventory, build_info=self.build_info,
                       helper_inventory=self.helper_inventory, helper_build_info=self.helper_build_info,
                       expected_helper_protocol=2, expected_helper_bundle_digest=self.helper_digest, private_key=self.key,
                       expected_fingerprint=self.fingerprint, previous_version="2027.1.11.0", previous_serial=23, serial=24,
                       issued="2027-01-02T13:00:00Z", expires="2027-01-03T13:00:00Z", output=output,
                       now=dt.datetime(2027, 1, 2, 14, tzinfo=signer.UTC))
        options.update(kwargs)
        return signer.sign_release(**options)

    def test_exact_bytes_and_signature_verify_and_tamper_fails(self):
        out = self.base / "signed"
        self.assertEqual(self.fingerprint, self.sign(out))
        prefix = self.asset.removesuffix("-Setup.exe")
        manifest = out / (prefix + ".update.json")
        signature = out / (prefix + ".update.sig")
        spki = out / "beta-release-key.spki.der"
        self.assertEqual(self.spki, spki.read_bytes())
        self.assertEqual(self.fingerprint + "\n", (out / "beta-release-key.spki.sha256").read_text())
        self.assertEqual(384, signature.stat().st_size)
        payload = json.loads(manifest.read_bytes())
        self.assertEqual(2, payload["schema"])
        self.assertEqual(24, payload["serial"])
        self.assertEqual(self.descriptor["sha256"], payload["sha256"])
        self.assertEqual(self.descriptor["payload_closure_sha256"], payload["payload_closure_sha256"])
        self.assertEqual(self.helper_digest, payload["helper_bundle_sha256"])
        self.assertEqual(2, payload["helper_protocol"])
        command = [signer.OPENSSL, "dgst", "-sha256", "-verify", str(spki), "-keyform", "DER", "-signature", str(signature),
                   "-sigopt", "rsa_padding_mode:pss", "-sigopt", "rsa_pss_saltlen:32", str(manifest)]
        self.assertEqual(0, subprocess.run(command, capture_output=True).returncode)
        manifest.write_bytes(manifest.read_bytes() + b" ")
        self.assertNotEqual(0, subprocess.run(command, capture_output=True).returncode)
        with self.assertRaises(ValueError):
            self.sign(out)

    def test_exact_180_day_validity_accepted(self):
        manifest = signer.verify_descriptor(self.descriptor, "2027.1.11.0", 23, 24,
            "2027-01-02T13:00:00Z", "2027-07-01T13:00:00Z", dt.datetime(2027, 1, 2, 14, tzinfo=signer.UTC))
        self.assertEqual("2027-07-01T13:00:00Z", json.loads(manifest)["expires_utc"])

    def test_wrong_ledger_key_or_installer_never_creates_output(self):
        for name, changes in {
            "fingerprint": {"expected_fingerprint": "a" * 64},
            "floor": {"previous_serial": 24},
            "version": {"previous_version": self.version},
            "hash": {"descriptor": dict(self.descriptor, sha256="f" * 64)},
            "closure": {"descriptor": dict(self.descriptor, payload_closure_sha256="f" * 64)},
            "helper-closure": {"descriptor": dict(self.descriptor, helper_bundle_sha256="f" * 64)},
            "helper-protocol": {"descriptor": dict(self.descriptor, helper_protocol=3)},
            "helper-ledger-pin": {"expected_helper_bundle_digest": "f" * 64},
            "helper-ledger-protocol": {"expected_helper_protocol": 3},
            "size": {"descriptor": dict(self.descriptor, size=1)},
            "url": {"descriptor": dict(self.descriptor, url="https://evil.example/asset")},
            "identity": {"descriptor": dict(self.descriptor, tag="v2027.1.12.0-beta.06")},
            "future": {"issued": "2027-01-02T15:00:00Z"},
            "expired": {"expires": "2027-01-02T14:00:00Z"},
            "validity": {"expires": "2027-07-01T13:00:01Z"},
        }.items():
            with self.subTest(name=name):
                out = self.base / name
                with self.assertRaises(ValueError):
                    self.sign(out, **changes)
                self.assertFalse(out.exists())

    def test_keys_and_installers_with_symlinks_or_loose_permissions_refused(self):
        alias = self.base / "symlink.pem"
        alias.symlink_to(self.key)
        with self.assertRaises(OSError):
            self.sign(self.base / "key-symlink-output", private_key=alias)
        self.key.chmod(0o644)
        try:
            with self.assertRaises(ValueError):
                self.sign(self.base / "world-readable-output")
        finally:
            self.key.chmod(0o600)
        symlink_dir = self.base / "installer-alias"
        symlink_dir.mkdir()
        installer = symlink_dir / self.asset
        installer.symlink_to(self.installer)
        with self.assertRaises(OSError):
            self.sign(self.base / "installer-symlink-output", installer=installer)

    def test_inventory_path_order_digest_and_build_provenance_must_match(self):
        root = self.base / "bad-inventory"; root.mkdir()
        inventory = root / "PACKAGE-FILES.SHA256"
        build_info = root / "BUILD-INFO.txt"
        build_info.write_bytes(self.build_info.read_bytes())
        base = self.inventory.read_bytes()
        for name, raw in {
            "duplicate": base + ("b" * 64 + "  squadock.windows.exe\n").encode("ascii"),
            "traversal": base + ("b" * 64 + "  x/../bad.dll\n").encode("ascii"),
            "inventory-self": ("b" * 64 + "  PACKAGE-FILES.SHA256\n").encode("ascii") + base,
            "crlf": base.replace(b"\n", b"\r\n"),
            "unsorted": b"\n".join(reversed(base[:-1].split(b"\n"))) + b"\n",
        }.items():
            with self.subTest(name=name):
                inventory.write_bytes(raw)
                descriptor = dict(self.descriptor, payload_closure_sha256=hashlib.sha256(raw).hexdigest())
                with self.assertRaises(ValueError):
                    self.sign(root / name, descriptor=descriptor, payload_inventory=inventory, build_info=build_info)
        build_info.write_text("Version: 2027.1.13.0\nCommit: 0123456789abcdef0123456789abcdef01234567\n")
        raw = (hashlib.sha256(build_info.read_bytes()).hexdigest() + "  BUILD-INFO.txt\n" + "a" * 64 + "  Squadock.Windows.exe\n").encode("ascii")
        inventory.write_bytes(raw)
        with self.assertRaises(ValueError):
            self.sign(root / "wrong-version", descriptor=dict(self.descriptor, payload_closure_sha256=hashlib.sha256(raw).hexdigest()),
                      payload_inventory=inventory, build_info=build_info)

    def test_independent_helper_inventory_protocol_and_build_identity_must_match(self):
        root = self.base / "bad-helper"; root.mkdir()
        inventory = root / "HELPER-FILES.SHA256"
        build_info = root / "HELPER-BUILD-INFO.txt"
        build_info.write_bytes(self.helper_build_info.read_bytes())
        # Modifying the helper bundle, even with a matching downloaded descriptor,
        # does not match the previously enrolled ledger digest.
        changed = self.helper_inventory.read_bytes() + ("c" * 64 + "  other.dll\n").encode("ascii")
        inventory.write_bytes(changed)
        digest = hashlib.sha256(changed).hexdigest()
        with self.assertRaises(ValueError):
            self.sign(root / "untrusted-rotation", descriptor=dict(self.descriptor, helper_bundle_sha256=digest), helper_inventory=inventory, helper_build_info=build_info)
        # An independently provided ledger digest still cannot authorize a
        # mismatched protocol or helper build identity in the exact bytes.
        for name, content in {
            "protocol": "Squadock.UpdateHelper — PROTECTED UPDATE HELPER\nProtocol: 3\nVersion: 2.0.0.0\nCommit: abcdef0123456789abcdef0123456789abcdef01\nExecutionEnabled: true\n",
            "version": "Squadock.UpdateHelper — PROTECTED UPDATE HELPER\nProtocol: 2\nVersion: 3.0.0.0\nCommit: abcdef0123456789abcdef0123456789abcdef01\nExecutionEnabled: true\n",
            "commit": "Squadock.UpdateHelper — PROTECTED UPDATE HELPER\nProtocol: 2\nVersion: 2.0.0.0\nCommit: 0000000000000000000000000000000000000000\nExecutionEnabled: true\n",
            "disabled-qa": "Squadock.UpdateHelper — DISABLED QA FOUNDATION\nProtocol: 2\nVersion: 2.0.0.0\nCommit: abcdef0123456789abcdef0123456789abcdef01\nExecutionEnabled: false\n",
            "disabled-claim": "Squadock.UpdateHelper — PROTECTED UPDATE HELPER\nProtocol: 2\nVersion: 2.0.0.0\nCommit: abcdef0123456789abcdef0123456789abcdef01\nExecutionEnabled: false\n",
            "missing-claim": "Squadock.UpdateHelper — PROTECTED UPDATE HELPER\nProtocol: 2\nVersion: 2.0.0.0\nCommit: abcdef0123456789abcdef0123456789abcdef01\n",
        }.items():
            with self.subTest(name=name):
                build_info.write_text(content)
                raw = (hashlib.sha256(build_info.read_bytes()).hexdigest() + "  HELPER-BUILD-INFO.txt\n" + "b" * 64 + "  Squadock.UpdateHelper.exe\n").encode("ascii")
                inventory.write_bytes(raw)
                digest = hashlib.sha256(raw).hexdigest()
                with self.assertRaises(ValueError):
                    self.sign(root / name, descriptor=dict(self.descriptor, helper_bundle_sha256=digest), expected_helper_bundle_digest=digest,
                              helper_inventory=inventory, helper_build_info=build_info)

    def test_duplicate_unexpected_descriptor_refused(self):
        path = self.base / "descriptor.json"
        path.write_text(json.dumps(self.descriptor))
        self.assertEqual(self.descriptor, signer.read_descriptor(path))
        path.write_text(json.dumps(self.descriptor)[:-1] + ',"size":4}')
        with self.assertRaises(ValueError):
            signer.read_descriptor(path)
        path.write_text(json.dumps(dict(self.descriptor, extra="bad")))
        with self.assertRaises(ValueError):
            signer.read_descriptor(path)


if __name__ == "__main__":
    unittest.main()
