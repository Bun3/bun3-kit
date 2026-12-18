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

## Updating a consumer

Edit the sources in `common/src/Bun3.RepositoryTools` and test the direct import in bun3-kit.
Increment the version in the nuspec before distributing a changed package. From the kit root, run

```sh
dotnet pack common/src/Bun3.RepositoryTools/Bun3.RepositoryTools.nuspec -o <consumer>/.github/style/packages
```

Update the consumer's version pin and refresh its lock file with `dotnet restore .github/style --force-evaluate -p:RestoreLockedMode=false`.
Remove the superseded archive and run the full and staged checks. The archive contains source and build instructions only.
