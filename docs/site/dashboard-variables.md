# Dashboard: variables and settings

A run often needs something that does not belong in a committed file, such as a password or an API
key. [The dashboard](dashboard.md) keeps those for each project and environment, and hands them to the
runs it starts. It also shows every setting a run gets and where its value comes from.

## Run variables

**Variables**, beside the environment, sets environment variables for the runs the dashboard starts.
Use it for what does not belong in a committed `precept.{environment}.json`: an API key, a
password, a connection string. It also overrides any setting for your runs without editing a file,
because every setting is a variable: `PRECEPT_WEB__HEADLESS=false` overrides `Web:Headless`. See
[Environment variables](environment-variables.md#the-rule) for how a key becomes a name.

Each project has one set of variables per environment, and one set that every environment gets. A
run gets the every-environment set first, and the picked environment's set on top of it. A name in
both takes the environment's value. Names are compared without case, as the settings are.

- **Add variable** adds a row. **Save** replaces the whole set. A row with no name and no value is
  left out.
- **Secret** hides the value as you type it. Once it is saved the page never shows it again, even
  to you: the row says it is set, and typing replaces it. To stop treating a value as secret, type it
  again.
- **The run bar** shows how many variables the run was handed, and their names when you point at
  it. It never shows their values.
- **A change** applies to the next run. A run already building or running keeps the variables it
  started with.

One set can take up to 64 KB. The page says so when a set is larger, and saves nothing.

The variables go to the test app only. The build gets none, so a secret never reaches MSBuild, a
binary log or a build server. Your own `PRECEPT_*` variables, set where you started the dashboard,
are still passed on, and a variable set here replaces one of the same name.

### Using them outside the dashboard {#run-variables-outside-the-dashboard}

A run you start in a terminal takes the same variables when you name the project after `dashboard:`,
so a password is kept in one place:

```bash
dotnet run --project tests/Acme.Tests -- --precept-variables dashboard:tests/Acme.Tests/Acme.Tests.csproj --precept-environment stage
```

It gets the every-environment set with the set of the environment it runs against on top. The
dashboard does not have to be running. Unlike a run the dashboard starts, a variable already set in
the terminal wins. See [Variables from a file](environment-variables.md#variables-from-a-file).
A coding agent finds them with `precept_explain_secrets`, which gives it their names and this
command, and never the values. See [Running with secrets](coding-agents.md#running-with-secrets).

### Importing a .runsettings or .env file {#importing-a-runsettings-file}

A suite usually has its variables in a `.runsettings` file for Visual Studio, or in a `.env` file.
**Import file** in the Variables dialog takes them from either instead of you typing them in. The
content decides which it is, so the file can have any name.

```xml
<RunSettings>
  <RunConfiguration>
    <EnvironmentVariables>
      <PRECEPT_WEB__HEADLESS>true</PRECEPT_WEB__HEADLESS>
      <SHOP_API_PASSWORD>hunter2</SHOP_API_PASSWORD>
    </EnvironmentVariables>
  </RunConfiguration>
</RunSettings>
```

1. Open **Variables** and pick the set to import into: one environment, or **Every environment**.
2. Press **Import file** and choose the file. A file picker may hide names that start with a dot: on
   macOS, press Command+Shift+Period to show them. The dialog says how many variables the file
   sets, and lists everything it does not take, with the reason.
3. Press **Merge into this set** to set the file's variables and keep the rest of the set, or
   **Replace this set** to keep only the file's.
4. Check the rows. Each one the import adds is marked **new**, each one it changes **changed**, and
   both say which file they came from. After **Replace this set**, the dialog lists the variables
   **Save** would remove.
5. Press **Save**. Until then nothing is stored, and **Discard** undoes the import.

A `.env` file is read by [the rules a run uses](environment-variables.md#variables-from-a-file), and
one with a line that cannot be read is refused whole, with the line number. Of a `.runsettings` file,
this is taken and this is not:

- **Taken:** every entry under `RunConfiguration/EnvironmentVariables`, by element name, with its
  value exactly as written. Nothing in a value is expanded: `%HOME%` and `$(Var)` arrive as those
  characters.
- **Secret:** a name containing `PASSWORD`, `PWD`, `SECRET`, `TOKEN`, `APIKEY`, `ACCESSKEY`,
  `PRIVATEKEY`, `CONNECTIONSTRING`, `CREDENTIAL`, `WEBHOOK`, `AUTHORIZATION` or `COOKIE`, ignoring `_`, `.`, `-` and case,
  starts with **Secret** ticked. Untick it before saving if it is not one. A variable already secret
  in the set stays secret.
- **Not taken:** `TestRunParameters`. A test run parameter is not an environment variable, so add it
  by hand under the name your code reads. Also not taken: a [name the dashboard refuses](#names-and-values-it-accepts),
  a name that appears twice (the first one is taken), and an entry with elements inside it. The rest
  of the file, such as `ResultsDirectory`, is VSTest's and is ignored.

The file goes to the dashboard to be read, behind the page key, and is not kept. It can be at most
256 KB, and is UTF-8 or UTF-16 with a byte order mark. A file with a `<!DOCTYPE>` is refused, so the file cannot pull in another file while it is
read.

### Sharing variables as an encrypted string {#sharing-variables}

A set can be sent to a teammate as a string that starts `precept-env:v1:`, encrypted with a passphrase
you choose. The Precept Test Explorer for VS Code makes and reads the same strings, so either of you
can use either tool.

**To share**, pick the set under **Variables** and press **Share**. Type a passphrase of at least 8
characters, twice, and press **Make string**. Send the passphrase another way than the string.

- The string for one environment holds everything a run on it gets, so the variables for every
  environment are in it too.
- Only what is saved is shared. Save or discard your changes first.

**To import**, pick the set to import into, press **Import shared string**, paste the string and type
its passphrase. The dialog shows which project and environment the string was made for as soon as you
paste it, and warns when that is not the set you have open. After **Decrypt** it works like a file:
merge or replace, check the rows, and press **Save**.

- Every variable starts with **Secret** ticked, because the string does not say which ones are.
- A string made in VS Code from the base configuration names no environment. Importing it into
  **Every environment** gives its variables to all of them. Pick one environment if that is not what
  you want.

The values are encrypted with AES-256-GCM, with a key made from the passphrase by scrypt. The project,
the environment and the number of variables can be read without it. The passphrase goes to the
dashboard to do the work and is not kept. A weak passphrase can be guessed by anyone who has the
string, so treat a string that got out as you would a leaked secret.

### Names and values it accepts

Some names are refused, because the dashboard decides them itself or they change how .NET runs
rather than how the tests run:

| Refused | Why |
| --- | --- |
| `PRECEPT_ENVIRONMENT`, `DOTNET_ENVIRONMENT` | The environment is picked beside the Run button. A variable would have the run report one environment while using the settings of another. |
| `PRECEPT_DASHBOARD` | The dashboard follows every run it starts, and `Never` would stop that. |
| `PRECEPT_DASHBOARD_FILE` | It moves the dashboard's own files, and is read from where you start the dashboard. |
| `DOTNET_*`, `COMPlus_*`, `CORECLR_*`, `COR_*`, `LD_*`, `DYLD_*` | These change the .NET runtime or the loader, and can make the test app load code of their choosing. |

A name can hold letters, digits, `_`, `.` and `-`, and cannot start with a digit. A value can be
empty, and an empty value is still a value: `PRECEPT_FILTER__EXCLUDE=` clears what the overlay
set.

A variable that sets a Precept setting is checked against that setting's type when you save it,
because a value the run cannot bind stops it before its first test:

- A boolean has to be `true` or `false`.
- A number has to be a whole number.
- A setting with fixed choices takes one of their names, such as `Class` or `Test` for
  `ParallelScope`.
- A setting that allows no value can be left empty.

[Value formats](environment-variables.md#value-formats) has the details. A variable that sets no
setting Precept knows is not checked.

### Where they are kept

The variables are kept in `~/.precept/dashboard-variables.json`, next to the project list. Only
you can read the file, and it holds the values as written, secrets included. It is the same
protection `dashboard.json` and `dashboard.db` have.

A file that is not valid JSON is kept as
`dashboard-variables.json.bak`, and runs start without variables. A file the dashboard could not
open is left alone, and changes are not saved until the dashboard restarts.

Removing a project from the list does not delete its variables: adding it back brings them back.

A test that logs a secret puts it in the run's output and its log, like any other line. The
dashboard does not hide values in what a test writes.

## Project settings

**Project settings**, beside **Variables**, shows every setting the project's runs get on one
environment, and where each value comes from. You can override any of them for the runs the dashboard
starts. Nothing in it writes to a settings file.

Each row is one setting, with the variable that sets it under its key. There is one column for each
place a value can come from, in the order a run applies them:

| Column | Where the value comes from |
| --- | --- |
| **Default** | The setting's default, when Precept states one. A default the machine decides, such as `MaxParallelism`, is left blank. |
| **precept.json** | The project's settings file. |
| **precept.{environment}.json** | The picked environment's overlay. |
| **Dashboard's environment** | A `PRECEPT_*` variable set where you started the dashboard. Every run the dashboard starts inherits it. The column appears only when there is one. |
| **Run variable** | The project's [run variables](#run-variables) for this environment. |
| **A run gets** | The value a run gets, and which column it came from: the last one that sets it. |

- **The list** shows the settings that something sets. Tick **Every setting, not only those set**
  to list every setting Precept has, at its default, so you can override one the files leave
  alone. The filter matches a key, a variable name or a value.
- **Override** opens an editor in the row. A boolean or a setting with fixed choices is picked from
  a list, anything else is typed, and **Secret** hides it as in the Variables dialog. **Save** adds
  the variable to this environment's run variables, so it also appears under **Variables**.
- **Change** and **Remove** appear on a setting this environment's run variables already override.
  One from the set every environment gets says **every environment**; change or remove that one
  under **Variables**.
- **No override** is offered for `Environment`, which the environment picker decides, or for
  `Dashboard`. A list or map, such as `TestData:Files`, is set one entry at a time: the row says
  which variable sets the first entry. Hover over the dash for the reason.
- **Hidden values.** A setting whose name reads as a secret, such as `Reporting:Teams:WebhookUrl`
  or `Web:HttpCredentials:Password`, has every value masked, including the one in the file. So
  does a setting overridden by a secret run variable. The page is never sent those values.
- **An empty value** is shown as `""`. It is a value, and replaces whatever came before it.
- **A key Precept does not know**, such as a section of your own or a misspelt key, is listed in
  italics as "not a Precept setting".
- **Notes** above the table say when the picked environment has no overlay file, or when a file
  could not be read.

The settings files are read from the project folder. A build copies them beside the test app,
which is where a run reads them, so the two match once the project is built. The settings, their
types and their defaults are those of the dashboard's own Precept version. A project on an older or
newer Precept may have a setting the dashboard lists as unknown, or lack one it lists.
