# Code signing policy

**Status: planned, not approved by SignPath.** No SquadDock binary or installer is currently signed. Public unsigned QA betas are kept distinct from signed releases. We intend to apply to the free open-source
program operated by [SignPath.io](https://about.signpath.io/) and
[SignPath Foundation](https://signpath.org/). A certificate from that program
would identify SignPath Foundation as publisher, not Sony or the Chiaki team.

## Release policy

- Sign only original SquadDock release artifacts built from the reviewed
  public repository (RaNd250/SquadDock) by GitHub-hosted CI, with origin
  verification enabled. Never use another project's signing account/key.
- The release executable and installer must identify SquadDock and the same
  release version. Respect the license and signing status of upstream files;
  do not sign third-party binaries as our own.
- No signatures for forks, PR builds, arbitrary uploaded files or unreviewed
  test builds. Separate unsigned QA from approved release signing.
- A maintainer manually approves every release-signing request. Any missing
  metadata, invalid signature, timestamp or unexpected certificate blocks
  release. Verify the signed artifact before publishing its SHA-256 digest.
- Require MFA for GitHub and SignPath, least-privilege submission credentials,
  protected release references, and reviewed CI/configuration changes.

## Roles

Proposed initial author, reviewer and signing approver: Anastasios Charalampakis
([RaNd250](https://github.com/RaNd250)), the repository maintainer.
Any future contributors' changes must be reviewed before release. Actual
SignPath role configuration and MFA compliance must be confirmed at enrollment.

## Privacy and support

See [Privacy](privacy.md). SquadDock is independent of PlayStation and Sony.
For project support use the [repository issues](https://github.com/RaNd250/SquadDock/issues)
or hello@squadock.cc. Do not post passwords, access tokens or account logs.

See our [release signing setup](signpath/README.md) for the remaining work.
