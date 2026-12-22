# Several users and signing in

This page is for a suite whose tests need more than one user at once, or that spends too much time
signing in. It builds on [Browsers](browsers.md).

## More than one user in a scenario

`Browser.StartAsync()` starts the test's own session. Pass a name to open another one beside it, in
the same browser but sharing nothing else: its own context, its own cookies, its own storage:

```csharp
var alice = await Browser.StartAsync("alice");
var bob = await Browser.StartAsync("bob");

await alice.Page.GetByRole(AriaRole.Button, new() { Name = "Share" }).ClickAsync();
await Assert.That(bob.Page.GetByText("Alice shared a document")).ToBeVisibleAsync();
```

While [the dashboard](dashboard.md#runs) is open, you can watch any running Chromium session
live, headless ones included.

Every member of `Browser` takes the name, so `Browser.PageAsync("bob")` and
`Browser.GoToAsync("/inbox", "bob")` reach the same session. Asking for a name twice in one test
returns the session that name already has. Each session is disposed with the test.

Each session also files its artifacts under its own name, such as `failure-alice.png` and
`trace-bob.zip`. Two users failing in one scenario do not overwrite each other's evidence.

### Page objects for two users

Page objects read `IPageContext.Page` on every use, and that property is assignable. Acting as
another user means pointing the context at their page:

```csharp
context.Page = (await Browser.StartAsync("bob")).Page;
await signIn.SignInAsync("bob", password);              // every page object is now Bob's

context.Page = alice.Page;                              // and back again
```

There is one context per test, and every page object follows it together, which is what keeps this
to one assignment rather than a second set of objects. The cost is that the context points at one
page at a time, so three things are the suite's own to handle:

- **Two users acting at the same moment**, such as a wait armed on Bob's page while Alice clicks,
  needs Bob's `IPage` directly. One property cannot be two pages.
- **A page object holding state** holds it for the test, not for a user. Two users sharing one
  instance share whatever it remembers.
- **Restoring after a failure.** An assertion that throws between the two assignments leaves the
  context on the wrong user for the rest of the scenario, including its `[AfterTest]` hook. Put the
  restore in a `finally`, or a Reqnroll `[AfterScenario]`, where it matters.

A suite where the first cost bites often can give each user an actor instead of sharing one
context. See [Screenplay](screenplay.md), which drives these same named sessions.

A test that starts only named sessions has no default session for the injected context to fall back
to. The error says so by name, rather than claiming the test never opened a browser:

```
No browser session has been started for this test. … This test has started 'alice' and 'bob',
which the injected context does not follow until it is pointed at one:
context.Page = (await Browser.StartAsync("bob")).Page.
```

## Signing in once

A suite that signs in per test spends most of its run signing in. Playwright's storage state, the
cookies and local storage of a signed-in context, turns that into one sign-in for the whole run.
`IPreceptStartup.BeforeRunAsync` is where it happens:

```csharp
public async Task BeforeRunAsync(IServiceProvider services)
{
    await using var session = await services.GetRequiredService<BrowserFactory>().NewSessionAsync();

    await session.Page.GotoAsync("/sign-in");
    await session.Page.GetByLabel("Email").FillAsync("qa@example.com");
    await session.Page.GetByLabel("Password").FillAsync(Environment.GetEnvironmentVariable("QA_PASSWORD"));
    await session.Page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();

    await session.SaveStorageStateAsync();
}
```

Every session started from then on begins signed in. `BeforeRunAsync` has no test to belong to,
which is why the session comes from `BrowserFactory.NewSessionAsync()` rather than from `Browser`.
It records nothing, no trace, no video and no screenshot, because there is no test to attach any of
it to.

The state is filed under the session's name, and a session starts from the state filed under *its*
name. That is what gives a suite two identities:

```csharp
await using var admin = await factory.NewSessionAsync("admin");
// sign in as an administrator, then:
await admin.SaveStorageStateAsync();
```

```csharp
var admin = await Browser.StartAsync("admin");   // already signed in as one
```

A state produced somewhere else, by a previous run or by a tool outside the suite, is named as a
file instead, and seeds the default identity:

```json
{
  "Web": { "StorageState": "auth.json" }
}
```

The path is resolved against the working directory, which is normally the test project's output. A
file that is not there fails the run. Seeding silently from nothing would leave every test signed
out, with every failure worded as though the application had rejected the credentials.

An application that keeps its sign-in outside cookies and local storage needs more saved. Pass
Playwright's own options and they go to `StorageStateAsync` unchanged:

```csharp
await session.SaveStorageStateAsync(new BrowserContextStorageStateOptions { IndexedDB = true, Opfs = true });
```

`IndexedDB` adds the page's databases, and `Opfs` adds its origin private file system.

### Keeping a sign-in between runs

A saved state lasts for the run. To have the next run start signed in too, keep it on disk:

```json
{
  "Web": { "KeepStorageStates": "Auto" }
}
```

| Value | What it does |
| --- | --- |
| `Never` | The default. The state is kept in memory, for this run only. |
| `Auto` | Kept on disk on your own machine. On a build agent, in memory only. |
| `Always` | Kept on disk everywhere, a build agent too. |

- **Where:** `PreceptStorageStates` next to the built test app, for example
  `bin/Debug/net10.0/PreceptStorageStates`. Each session has its own file: `default.json` for the
  default session, `session-<name>.json` for a named one.
- **Not published:** the folder is outside `ArtifactDirectory`, so it is not attached to a test,
  copied into the TRX or uploaded by a reporter. Only your account can read the files.
- **Loaded once**, when the run opens its first browser. Every session then starts from the file
  saved under its name. If `StorageState` is set too, it wins for the default session.
- **Parallel tests** share one copy in memory and need no locking. Two runs at the same time each
  read whole files, and the last save wins.
- **A file that cannot be read** is deleted, and that session starts signed out.

A kept state can outlive the session on the server, for example when it expires overnight. The test
then starts signed out. Use this when your suite signs in again whenever the application shows its
sign-in page. To start over, delete the folder.

`Auto` stays off on a build agent on purpose. A self-hosted agent keeps its folders between builds,
and the next pipeline to use it would start signed in as your test user.

A saved state is never attached to the test as an artifact, whatever else the module attaches. It
holds a session cookie or a bearer token, which is the credential itself, and an artifact goes
wherever the report goes. It is also kept out of the test's trace and HAR: a session starts from it
before anything is recorded.

What the test does after that is recorded as usual, and a signed-in test sends its cookies with
every request. See [Traces and HARs hold credentials](browser-recordings.md#traces-and-hars-hold-credentials).
