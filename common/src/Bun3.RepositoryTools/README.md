# Bun3.RepositoryTools

This source package builds a repository-local style checker with the .NET 10 SDK and its bundled Roslyn assemblies.
Run `dotnet run --project .github/style` at the repository root, or add `-- --staged` to check only the index.
On Windows, `setup.bat` installs the pre-commit check, Git LFS hooks and shared skills for installed AI CLIs.
Use `setup.bat -HooksOnly` to skip the AI setup. Existing custom hooks and custom hook directories are preserved.

## Integration

- Keep one Git pathspec per line in `.github/style/paths.txt`. Avoid blank lines and single quotes.
- Import `build/Bun3.RepositoryTools.props` directly in bun3-kit. Other repositories can reference the exact
  NuGet version with `PrivateAssets="all"` in a net10.0 console project under `.github/style`.
- Keep the bootstrap batch file, CI triggers, editor preferences and AI plugin manifests in each repository.
  The installer reads the enabled bun3-skills plugins from `.claude/settings.json`. It links an existing
  `.agents/skills` directory for Claude Code and handles repositories without local skills.
- The hook reads staged files. The full check reads tracked and non-ignored untracked files.
  Neither check reformats files. Short array initializers may stay inline.

## Release and automatic updates

Test the direct import in bun3-kit with `dotnet run --project .github/style` and run
`python -m unittest discover common/tools`. Bump the nuspec version and push a matching
`Bun3.RepositoryTools/vX.Y.Z` tag on the reviewed commit. The release workflow builds and publishes
the source package. Use a new version for every release.

Consumers using [Bun3 updates](https://github.com/Bun3/bun3-kit/tree/main/common/tools) check
daily or on manual dispatch from the default branch. Enable Actions pull request creation and
squash merging in the consumer. The workflow verifies the release digest and opens a pull request
updating the archive, version pin and lock file together. It squash merges the tested tools commit
only after the full C# check passes. Unity package updates require manual review.

Pull the merged commit. Run `setup.bat` again if the installer or hook template changed.
