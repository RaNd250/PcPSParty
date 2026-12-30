"""Generate a loopback-only derivative from the exact pinned AGPL provider.

No original source is copied into the project; the generated build file is
disposable. Do not enable the upstream optional legacy-signature mode.
"""
import argparse
import hashlib
from pathlib import Path


PINNED_SOURCE_SHA256 = "02569e98d0bd7f0a72ac084b4a55f232604357483036f727e5ed685eba3c58ef"

ORIGINAL = """      for (const auto& server : profile_.ice_servers) {
        if (!server.starts_with("stun:"))
          return unexpected(PeerConnectionError::invalid_argument);
        configuration.iceServers.emplace_back(server);
      }
      configuration.disableAutoNegotiation = true;
      configuration.allowSha1DtlsSignatures = profile_.accept_sha1_signatures;"""

RESTRICTED = """      // SquadDock synthetic QA: no ICE server or deprecated signature mode.
      if (!profile_.ice_servers.empty() || profile_.accept_sha1_signatures)
        return unexpected(PeerConnectionError::invalid_argument);
      configuration.bindAddress = "127.0.0.1";
      configuration.disableAutoNegotiation = true;"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    source = args.source.read_bytes()
    if hashlib.sha256(source).hexdigest() != PINNED_SOURCE_SHA256:
        parser.exit(1, "Pinned provider source digest mismatch.\n")
    text = source.decode("utf-8")
    if text.count(ORIGINAL) != 1:
        parser.exit(1, "Provider safety guard replacement did not match exactly.\n")
    changed = text.replace(ORIGINAL, RESTRICTED, 1)
    if "allowSha1DtlsSignatures" in changed:
        parser.exit(1, "Legacy signature configuration remains in generated provider.\n")
    args.output.write_text(
        "// Generated for SquadDock's isolated synthetic QA; AGPL-3.0-or-later.\n"
        "// Original upstream provider at pinned d15662d; restricted as above.\n"
        + changed,
        encoding="utf-8",
    )


if __name__ == "__main__":
    main()
