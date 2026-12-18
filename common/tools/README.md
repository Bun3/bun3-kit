# Bun3 consumer updates

Consumers call `.github/workflows/consumer-updates.yml` from the default branch with a matrix of
`tools` and `unity`. Pin both the reusable workflow and its `revision` input to the same audited commit.
Only the update logic is pinned. The checkout includes all release tags.

- Tools: bump the nuspec, merge the reviewed source and push a matching tag such as
  `Bun3.RepositoryTools/v0.2.0`. The release workflow packs the source and publishes a GitHub release.
  Consumers verify the digest, replace the archive and refresh the NuGet lock. Only an exact tools
  commit that passed the read-only style job can be squash merged.
- Unity: push a tag such as `com.bun3.chat/v0.3.0` matching the package version. Consumers update
  unpinned direct Git dependencies from this repository. Review the lock diff, open Unity, resolve
  dependencies and test gameplay before manually merging.
- Enable Actions PR creation under Settings → Actions → General or supply a repository-scoped
  `BUN3_UPDATE_TOKEN` with Contents and Pull requests read/write if allowed by organization policy.
  The tools path requires squash merging. No administrator bypass is used.
- Each kind permits one pending update. Re-run the workflow after reviewing or closing a stale PR.
  A closed proposal is skipped until the base or proposed version changes.
- Run `python -m unittest discover common/tools` with Git and the .NET 10 SDK installed.
