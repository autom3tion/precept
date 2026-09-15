# Precept.TestData

Test data management for Precept: environment-specific data sets for the users, clients, vehicles
and anything else a suite needs, generated values, factories that create and clean up data in the
system under test, and pooled records leased to one test at a time.

```bash
dotnet add package Precept.TestData
```

```csharp
services.AddPreceptTestData();
```

```json
// testdata.json, beside the test binary
{
  "users": {
    "admin": { "username": "admin@acme.test", "password": "{{env:ADMIN_PASSWORD}}" }
  },
  "clients": {
    "new": { "name": "Acme {{unique}}", "email": "acme-{{unique}}@acme.test" }
  }
}
```

```csharp
var admin = TestData.Get<TestUser>("admin");
var password = TestData.Value("users:admin:password");
```

`testdata.json` is overlaid by `testdata.{environment}.json` and then by `PRECEPT_TESTDATA__*`
environment variables. That is how a password reaches a run without being written down in the
repository.

Values may carry tokens such as `{{unique}}`, `{{run}}`, `{{guid}}`, `{{now:+2d}}`,
`{{date:-80y:-18y}}`, `{{decimal:1.00-99.99}}` and `{{pick:red|green|blue}}`. They are expanded when
a value is *read*, so a suite that inserts the same email address on every run stops failing on the
second one. `{{unique}}` is the same value throughout a scenario, so every step sees what the first
one created, and a retry generates a fresh one. `TestData.Resolve` expands tokens in a string that
came from a feature file, and `Resolve<T>` reads the result as a number or a date.

The module's types live in the root `Precept` namespace, so a step definition needs no further
`using`.

A coding agent can get all of this, checked against the project in front of it, from
`precept_explain_testdata` in [Precept.Mcp](https://autom3tion.github.io/precept-docs/Precept.Mcp.html).

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test framework built on Microsoft.Testing.Platform.
Full documentation: [test data](https://autom3tion.github.io/precept-docs/test-data.html#test-data) ·
[dynamic values](https://autom3tion.github.io/precept-docs/test-data.html#dynamic-values) ·
[factories](https://autom3tion.github.io/precept-docs/test-data.html#data-the-tests-have-to-create) ·
[pooled data](https://autom3tion.github.io/precept-docs/test-data.html#pooled-data) ·
[from Gherkin](https://autom3tion.github.io/precept-docs/test-data.html#from-gherkin)
