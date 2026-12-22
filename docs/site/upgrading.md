# Upgrading

All `Precept.*` packages are released together. Move every one of them to the new version at once,
in the whole solution, including a library of shared steps that references only `Precept.Core`. A mixed set is not supported, and it fails in ways that look like bugs.

While the major version is 0, a minor release may rename an API or a setting. Plan for a short pass
over the suite rather than a version bump on its own.

## See what you have and what is out

```bash
dotnet list package
dotnet package search Precept.TestPlatform --exact-match
```

Then read the [release notes](release-notes.md) from the version you have to the one you want. They
tell you which areas changed, and that is where to look hardest. An entry names a change, not every
line it touched, so the checks below still matter.

## Change the version

With central package management the versions are in `Directory.Packages.props`. Without it they are
in each `.csproj`. Update the tools in the same change, so that they describe the version you now
use:

```bash
dotnet tool update --global Precept.Mcp
dotnet tool update --global Precept.Dashboard
```

## Three things to check

A build that succeeds proves only the first one.

| Check | Finds |
| --- | --- |
| Build the solution | Types and members that were renamed or removed. |
| Compare every settings file with [the schema](precept.schema.json) | Keys the new version no longer knows. |
| Compare the values you rely on with the [settings reference](settings-reference.md) | Defaults that moved. |

**Build errors.** A missing type or member was usually renamed, not removed. Look for its
replacement on the page that covers the area before you rewrite the code around it. Do not hold one
package back to make the build pass.

**Settings keys.** Take the most care here. A key that no longer exists in `precept.json`, or in a
`precept.{environment}.json`, is not an error, and an editor does not underline it: the file may hold
[your own sections](configuration.md#your-own-settings), and the schema cannot tell those from a
mistake. The key stops doing anything, and the suite keeps passing without it.

**Defaults.** If the suite depends on a default, write the value into `precept.json`.

Then run `precept_diagnose_project` from the [MCP server](Precept.Mcp.md), if you use it, and run the
suite. The server reports `PMCP008` when its own version could disagree with the project's.

## When something is different afterwards

| Symptom | Cause |
| --- | --- |
| A Precept type, member or namespace is not found | It was renamed. See the release notes and the page that covers it. |
| A setting has no effect | Its key was renamed, so nothing reads it any more. |
| The suite passes but behaves differently | A default changed, or a setting now takes other values, for example a name instead of `true`. |
| `.feature` files produce no tests | Delete every `*.feature.cs` and build again. Reqnroll reuses the generated code until the feature file changes, so a new generator does not regenerate anything by itself. |
| A coding agent's advice does not fit the project | Its MCP server is another version. |
