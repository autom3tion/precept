# The Reqnroll integration

How feature files become tests, how the plugins are packed and configured, and where a step's output goes. What Reqnroll itself does not document is in [the README](../../README.md#notes-for-anyone-extending-the-reqnroll-integration).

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

## A trap in any `.targets` file

**`Update` on an item is honoured only outside a target.** Inside one, MSBuild ignores the attribute and puts the metadata on every item of the type.

At evaluation scope a metadata condition is legal, and is how `Precept.TestPlatform.targets` copies `precept*.json` without overriding what a project asked for:

```xml
<None Update="precept.json;precept.*.json">
  <CopyToOutputDirectory Condition="'%(CopyToOutputDirectory)' == ''">PreserveNewest</CopyToOutputDirectory>
</None>
```

The in-target form copied a consumer's whole loose project tree into `bin`, feature files included. That is what fed the duplicate discovery above.
