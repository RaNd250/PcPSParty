# SignPath readiness checklist

The project is not enrolled and has no signing credentials. The example
`release-steps.yml` is documentation, not an enabled GitHub workflow.
It must be incorporated into an approved, trusted release workflow only
after the steps below have been completed.

1. Complete AGPL source/license review, dependency inventory and a functioning
   Windows executable/installer. Build both in GitHub-hosted CI from a
   reviewed source ref. The current source installer is not an EXE.
2. Produce an initial reviewed release of the actual artifact type to be
   signed. The [SignPath terms](https://signpath.org/terms) require existing
   releases, project reputation, maintenance and documentation. Do not claim
   acceptance; do not release just to satisfy this checklist without approval.
3. Apply using [SignPath Foundation's form](https://signpath.org/apply).
   Repository: https://github.com/RaNd250/squadock. Project: Squadock (formerly SquadDock; existing pending application may need provider-side name correction before approval).
   Provide truthful release, licensing and maintainer information.
4. After admission, configure GitHub trusted origin for this repository,
   install the SignPath GitHub App only for this repository if required,
   confirm MFA, reviewer/approver roles, manual approval and applicable
   protected branch/ref policies. Do not use a self-hosted runner.
5. Upload a *sample* of our built artifact to generate an artifact
   configuration following [official documentation](https://docs.signpath.io/artifact-configuration/).
   Restrict the signing selectors to our own application and installer only;
   require ProductName Squadock and a common ProductVersion. Keep upstream
   binaries separate and their signatures intact. Record the approved
   configuration in the repo.
6. Define GitHub environment `release-signing` on protected release refs.
   Store a project-scoped submitter token in its SignPath API secret and
   the assigned IDs/slugs and confirmed certificate thumbprint in variables.
   Do not copy upstream credentials. Keep publication in a separate,
   explicitly approved stage and never run this from PRs or arbitrary refs.
7. Integrate the example steps immediately after the trusted build has
   produced the final owned artifact(s). Sign nested owned binaries before
   packaging/signing the installer as required by its format; do not simply
   sign the outer archive. Require manual approval in SignPath. Verify all
   owned executable signatures with `scripts/verify-windows-signature.ps1`
   on Windows, then verify the installer, its unpacked contents, and hashes.
8. Update the public policy and download pages only once there is confirmed
   acceptance and a real signed release. Keep all notices/source availability
   with the binary distribution.

References:
- https://docs.signpath.io/trusted-build-systems/github
- https://docs.signpath.io/origin-verification/
- https://github.com/chiaki-ng/chiaki-ng/blob/main/docs/code-signing-policy.md

The Chiaki policy inspired the design; its certificate, identities and
workflow credentials are not reused. Admission does not authorize PSN access.
