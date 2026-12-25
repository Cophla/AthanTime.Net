# Create a release locally or publish it to GitHub

Use [Deploy.cs](../tools/Deploy.cs) from the repository root. It reuses the
installer builder and reads the version from `Directory.Build.props`.
[AGENTS.md](../AGENTS.md#working-rules) requires explicit approval of the reviewed
changes before any commit, push, tag, draft release, or upload.

## Create a local release

Use a Windows build machine with the .NET 11 SDK to create all twelve required
packages in one run. From the repository root:

```powershell
dotnet run tools/Deploy.cs -- release path/to/RELEASE-NOTES.md
```

Use a clean checkout of the approved release commit. Set the intended version
in `Directory.Build.props` before committing it, and replace the notes path in
the command with your actual Markdown file.

The command runs Debug and Release tests, builds both Windows installers and
ten portable ZIPs, and stages them with the source ZIP, release notes and
`SHA256SUMS.txt` in `artifacts/release-candidates/v<version>`. It creates no
GitHub release or tag and needs no GitHub login. The build may download .NET
dependencies and packaging tools. You can share the output folder directly.

If the packages already exist, use `prepare` instead of `release` with the
same notes file. It verifies and stages the existing packages without rebuilding.

## Plan or split builds across machines

1. Inspect Git status and the proposed diff. Choose an unused version and
   prepare plain-language release notes. Review source and history for private
   data using the [GitHub readiness guide](GITHUB-READINESS.md).
2. Run `dotnet run tools/Deploy.cs -- plan`. On Windows the plan should list
   ten portable ZIPs and both x64 Setup editions. Check the
   [release checklist](RELEASE-CHECKLIST.md) before requesting approval.
3. After approval, commit the reviewed source. Use the same clean source tree
   for every build host. Use `dotnet run tools/Deploy.cs -- build` when you
   want to build and test first, then stage separately. Keep the packages and
   their `.build` receipts in `artifacts/packages`.
4. For a matching-host native package or a single matrix job, use
   `dotnet run tools/Deploy.cs -- build-target <rid>`. This skips the test suite
   and builds the two portable editions plus the host's native package for that
   RID where supported. Collect optional Linux DEBs and macOS DMGs with their
   receipts. On macOS or Linux, copy both Windows Setup files and their receipts
   from a Windows build of the same commit before running `release`. Confirm
   the native smoke tests that actually ran.
5. Run `dotnet run tools/Deploy.cs -- prepare path/to/RELEASE-NOTES.md`.
   This verifies the packages and their receipts against the clean checkout,
   then writes `artifacts/release-candidates/v<version>`. Review the notes,
   the twelve required binaries, the source ZIP, and `SHA256SUMS.txt`.
   For example, PowerShell's `Get-FileHash -Algorithm SHA256 <file>` checks
   an individual entry. A complete manifest covers thirteen files plus any
   optional native packages. This step can run before pushing to GitHub.

## Publish to GitHub (optional)

After approval, run the workflow on `main` with **publish** enabled to verify
and publish without downloading packages to your computer. The workflow uses
the notes at `docs/RELEASE-NOTES-<version>.md`. With the switch off, it only
builds, tests, and saves artifacts.

### Publish from a local checkout

Run the **Desktop release validation** workflow on the approved source. After
all five jobs succeed, run `dotnet run tools/Deploy.cs -- collect <run-id>`
from the matching local checkout. Collection verifies every package's source
tree and checksum before copying the artifacts. GitHub publication requires
both Windows setups, both Linux DEBs, both macOS DMGs and all ten portable ZIPs.

1. Push the approved source to GitHub main without rewriting history. The
   script requires the GitHub tree to match the clean local checkout, even
   when the two commit IDs differ. Check `gh auth status` locally and use an
   account authorized for the repository. Keep credentials out of chat and logs.
2. After approval of the release and assets, run
   `dotnet run tools/Deploy.cs -- publish path/to/RELEASE-NOTES.md`.
   The script verifies build receipts, stages the files, generates the source
   ZIP and SHA-256 manifest, uploads to a draft, and verifies the uploads
   before publishing. A version with a suffix such as `-beta.23` is a prerelease.
3. Verify the public release URL, tag commit, prerelease status, and asset list
   in GitHub. Keep earlier published versions and report the exact release and
   any native or signing checks still pending.

If an upload is interrupted, rerun with the same version, checkout, packages,
and receipts. The script reuses a matching draft and uploads only missing
assets. A mismatched asset, draft target, or existing tag needs inspection.
Keep the draft private until the cause is resolved. For script validation,
use an isolated checkout and a simulated GitHub CLI to exercise publication.
