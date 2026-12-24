# The Reqnroll integration

How feature files become tests, how the plugins are packed and configured, and where a step's output goes.

## The shape of it

```mermaid
flowchart TD
    settings["<b>precept.json</b><br/>the Reqnroll section"]
    feature["<b>.feature files</b>"]

    subgraph build["Build"]
        generator["<b>Precept.Reqnroll.Generator</b><br/>the generator plugin"]
        code["<b>.feature.cs</b><br/>Precept test classes"]
        generator --> code
    end

    subgraph run["Run"]
        runner["<b>Precept.TestPlatform</b>"]
        reqnroll["<b>Reqnroll</b><br/>runs the steps"]
        plugin["<b>Precept.Reqnroll.ReqnrollPlugin</b><br/>the runtime plugin"]
        runner --> reqnroll
        plugin -->|"outcomes, step trace"| runner
        reqnroll --> plugin
    end

    feature --> generator
    settings -->|"build-time keys"| generator
    code --> runner
    settings -->|"all other keys"| plugin
```

| | Generator plugin | Runtime plugin |
| --- | --- | --- |
| Project | `Precept.Reqnroll.Generator` | `Precept.Reqnroll.ReqnrollPlugin` |
| Runs in | MSBuild, on netstandard2.0 | The test process, on net10.0 |
| Reads its settings with | `PreceptSettingsFile` | `PreceptReqnrollSettings` |
| Packed in `Precept.Reqnroll` as | A file under `build/netstandard2.0/` | The package's own assembly |

Most mistakes here are silent: a build that stays green with scenarios missing, or discovered twice. The rules below exist for that reason.

## Packaging

- **The generator is never referenced at runtime.** It is packed *into* the package, and `_PreceptVerifyGeneratorIsPacked` fails the pack if it is missing.
- **Keep the assembly name `Precept.Reqnroll.ReqnrollPlugin`.** Reqnroll finds runtime plugins by the `*.ReqnrollPlugin.dll` convention.
- **Keep `IncludeAssets="all"` on `Reqnroll.Tools.MsBuild.Generation`.** Without it a consumer's feature files compile to nothing, silently and greenly.

### Feature files under `bin`

Reqnroll globs `**\*.feature` with no exclude. A feature file under `bin` is generated a second time, into a class named after the path, and every scenario is discovered twice.

`build/Precept.Reqnroll.targets` drops those files from the item. It is a *targets* file because a package's props are imported before Reqnroll's, where the glob is made.

## Settings

**Reqnroll is configured from `precept.json`, not `reqnroll.json`.** `PreceptReqnrollSettings`, in the runtime plugin's project, declares the `Reqnroll` section with Reqnroll's own defaults. Two readers use it, and they share no code:

| | Build-time keys | All other keys |
| --- | --- | --- |
| Read by | `PreceptSettingsFile`, in the generator | The runtime plugin |
| When | While the feature files compile | When the first scenario starts |
| Overlays and variables | Never: the code-behind is compiled once, before an environment is chosen | Apply |

`ReqnrollSettingsTests` feeds one file to both readers, and is what keeps the key names agreeing.

### At build time

The five keys are `FeatureLanguage`, `AllowRowTests`, `AddNonParallelizableMarkerForTags`, `AllowDebugGeneratedFiles` and `DisableFriendlyTestNames`.

- **The generator reads the file itself**, because it is netstandard2.0 inside MSBuild and can see none of Precept's configuration. It reads case-insensitively, with comments allowed.
- **An edit to `precept.json` has to regenerate the code-behind.** Reqnroll's generating target is incremental on the feature files, `reqnroll.json` and a hash of `ReqnrollProcessFeatureFileInputs`. So `build/Precept.Reqnroll.targets` adds the timestamp of `precept.json` to those items. The sample spells the same target out, being a `ProjectReference` consumer.

### At run time

Nothing registers the section. The runtime plugin binds it itself, in `RuntimePluginEvents.ConfigurationDefaults`.

- **A key in `precept.json` wins over `reqnroll.json`.** Despite its name, that event fires *after* Reqnroll has loaded `reqnroll.json`, and hands over the loaded object.
- **It reads through `PreceptTestContext.Current.Services`.** That exists because Reqnroll builds its global container from the generated `[BeforeTest]` hook, inside a test.
- **A startup that called `AddPreceptSettings<PreceptReqnrollSettings>(configure: …)` is honoured first.**

### What `reqnroll.json` is still for

Only `dependencies` and the Cucumber Messages `formatters` are still read from it. `unitTestProvider` needs no file at all, because both plugins call `UseUnitTestProvider`. That is why the sample and the template ship without one.

## Step classes

`PreceptTestObjectResolver`, in the runtime plugin, builds `[Binding]` classes, because Reqnroll's own container has no view of an `IServiceCollection`. Constructor parameters come from Precept's scope for the scenario first. What Precept does not know about, such as `ScenarioContext`, still comes from Reqnroll.

## The step trace

**Reqnroll's step trace belongs to the test, not the console.** `PreceptTraceListener` routes `ITraceListener` into `PreceptTestContext.Log`, and the runner publishes those lines as MTP's `StandardOutputProperty`.

- **Reqnroll's default listener uses `Console.WriteLine`**, which belongs to no test. The lines were invisible under `dotnet test` and in test explorers, interleaved between parallel scenarios, and absent from every report.
- **It can only be registered on the test-thread container.** Reqnroll resolves a listener out of the global container while still building it, which is what writes the "Loading plugin" lines. BoDi throws `ObjectContainerException` on re-registering an interface it has already resolved.
- **To see a passing scenario's steps on the console**, run with `--output Detailed --show-stdout All`. Under `dotnet test` the SDK's logger never lists passing tests at all.

## What Reqnroll does not document

Five things that cost debugging time:

1. Both plugins must register in `RegisterDependencies` / `RegisterGlobalDependencies`, **not** the `Customize*` events. Reqnroll resolves the unit test provider while building the container, before customization runs.
2. Reqnroll already emits its generated methods as `async`. Calling `CodeDomHelper.MarkCodeMemberMethodAsAsync` on them produces `async async Task`.
3. Scenario outline methods carry a hidden `__pickleIndex` parameter and a trailing `string[] exampleTags`. The tags array is not part of `SetRow`'s `arguments` and must be supplied positionally on every row, `null` included.
4. `TestClassGenerationContext.CurrentScenarioDefinition` is the only way to reach the Gherkin AST — and therefore the line numbers — from a provider callback. `SetRow` is not told which `Examples` row it is on, so rows are matched by their cell values against the flattened example tables.
5. The `ConfigurationDefaults` event, on both sides, fires *after* Reqnroll has loaded `reqnroll.json` and hands over the loaded object, so a value written there overrides the file rather than seeding it. That is what lets the `Reqnroll` section of `precept.json` win. The generator side reads the file itself (`PreceptSettingsFile`): it runs inside MSBuild on .NET Standard 2.0, where none of Precept's configuration exists, and the runtime side binds the section through `PreceptTestContext.Current.Services` — available because the generated `[BeforeTest]` hook is what first touches `TestRunnerManager`.

Changing the generator plugin does not invalidate Reqnroll's code-behind cache, which keys on the feature file. Delete `**/*.feature.cs` to force regeneration. Stale code-behind still navigates to the right scenario, because that path runs off the PDB; only the per-row `Examples` lines need the regenerated attributes.

## A trap in any `.targets` file

**`Update` on an item is honoured only outside a target.** Inside one, MSBuild ignores the attribute and puts the metadata on every item of the type.

At evaluation scope a metadata condition is legal, and is how `Precept.TestPlatform.targets` copies `precept*.json` without overriding what a project asked for:

```xml
<None Update="precept.json;precept.*.json">
  <CopyToOutputDirectory Condition="'%(CopyToOutputDirectory)' == ''">PreserveNewest</CopyToOutputDirectory>
</None>
```

The in-target form copied a consumer's whole loose project tree into `bin`, feature files included. That is what fed the duplicate discovery above.
