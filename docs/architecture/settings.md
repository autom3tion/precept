# Settings

How the environment of a run is decided, where its variables can come from, and how the schema and the settings reference are generated.

## Environment selection

Resolved once per run. The first of these that is set wins:

1. `--precept-environment`
2. `PRECEPT_ENVIRONMENT`
3. `DOTNET_ENVIRONMENT`
4. The `PreceptEnvironment` MSBuild property, carried into `runtimeconfig.json` by `build/Precept.TestPlatform.targets`
5. `"Environment"` in `precept.json`
6. `local`

## Variables for a run

`--precept-variables` (`RunVariables`) sets environment variables on the process before the settings load. Without the option, no file is looked for.

| Value | Where the variables come from |
| --- | --- |
| `<file>` | A `.runsettings` or `.env` file |
| `dashboard:<csproj>` | The dashboard's saved variables, for the environment the run resolves to |

- A file is applied before the environment is resolved, because it may set `PRECEPT_ENVIRONMENT`. `dashboard:` resolves the environment first, to know which variables to take.
- A variable that is already set is never replaced, and a value is never printed.
- Only the environment variables of a `.runsettings` apply. For the rest of that file, the replacement is `testconfig.json`.
- The project is spelled out after `dashboard:` because a test app does not know its project file.

### Shared code

These types live in Core because more than one tool reads the same formats.

| Type | What it owns | Used by |
| --- | --- | --- |
| `VariablesFile` | The one parser for `.runsettings` and `.env`. Follows the rules of the VS Code extension that exports both. | The runner, `precept_explain_secrets`, the dashboard's `.env` import |
| `DashboardVariables` | The shape of the dashboard's variables file, and the name rules. | The dashboard's `VariableStore` (the only writer), the runner, `precept_explain_secrets` |

- **The dashboard imports `.runsettings` through its own tolerant reader**, not `VariablesFile`, because it can show what it left out and a run cannot.
- **`precept_explain_secrets` prefers the dashboard's variables**, unless a file for the same environment holds a name the dashboard lacks.

### The VS Code extension's shared string

`SharedVariables`, in the dashboard, reads and writes the extension's `precept-env:v1:` string. `envShare.ts` in the extension owns the format, and a test holds a string made by the extension's own code. `Scrypt` is written out because .NET has none.

## The generated schema and reference

Both start from one catalogue, `ModuleCatalogue.SettingsSections`, the only list in the repository of every section of the settings file:

```
ModuleCatalogue.SettingsSections
  → SettingsSchema     → docs/site/precept.schema.json
  → SettingsReference  → the generated block in docs/site/settings-reference.md, rendered from the schema
```

- **`SettingsSchema`** reads the keys, types, enum values, defaults and descriptions off the settings types and their XML documentation. A setting added to a module reaches the schema in the commit that adds it.
- **`SettingsReference`** renders the schema as one annotated `precept.json` with every key at its default. It is spliced between two markers, so the prose around it stays authored.
- **`eng/schema.sh`** writes both, through `precept-mcp --emit-schema` and `--emit-settings`. `eng/schema.sh --check` runs in CI.

Three decisions to keep:

- **Both files are committed, not built at publish time.** A settings change is then reviewable as a documentation change. It also lands under `docs/`, the path filter that republishes the site.
- **A default the machine decides is left out of both.** `IsContinuousIntegration` is detected from the agent's variables. Stating it would make the files depend on where they were generated, and they would fail their own check on CI.
- **`additionalProperties` is never `false`.** A project's own sections, registered with `AddPreceptSettings<T>()`, are as valid in that file as Precept's. A schema that underlined them as mistakes would be worse than none.
