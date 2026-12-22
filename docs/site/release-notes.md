# Release notes

Every release of Precept, newest first. An entry lists what reaches a suite — features, fixes,
performance and anything that breaks. Documentation, build and test changes are left out.

The version number says how much a release moves. A fix bumps the patch and a feature bumps the
minor. While the major version is still 0, a rename or a removal bumps the minor as well, so a
minor release is not always a drop-in replacement.

Before moving a suite, read every entry between the version it references and the version you are
moving to, then work through [Upgrading](installing.md#upgrading). The entries say which areas
moved. The build, [the schema](precept.schema.json) and the
[settings reference](settings-reference.md) say exactly what.

This page is generated from the repository's changelog, so it names the pull request titles that
went into each release rather than prose written afterwards.

<!-- generated: releases -->

## 0.16.0 {#v0-16-0}

Released 2026-12-22.

### Features

- run variables from a file or the dashboard, and precept_explain_secrets

## 0.15.2 {#v0-15-2}

Released 2026-12-17.

### Fixes

- screenshot every tab on failure, Api:LogRequests, and .NET 10.0.16

## 0.15.1 {#v0-15-1}

Released 2026-11-24.

### Fixes

- dashboard opens a trace in the viewer of the Playwright that recorded it

## 0.15.0 {#v0-15-0}

Released 2026-11-19.

### Features

- Playwright 1.65 and Web:NavigationTimeoutMilliseconds

## 0.14.0 {#v0-14-0}

Released 2026-11-11.

### Features

- Playwright 1.64 and the settings it adds to Precept.Web

## 0.13.0 {#v0-13-0}

Released 2026-10-26.

### Features

- precept-dashboard, a local page that finds, runs and keeps your test runs

## 0.12.1 {#v0-12-1}

Released 2026-10-21.

### Fixes

- a planned Azure DevOps run files the suites below the one it names

## 0.12.0 {#v0-12-0}

Released 2026-09-19.

### Features

- recording modes for screenshots, traces, video and HAR

## 0.11.1 {#v0-11-1}

Released 2026-09-16.

### Fixes

- keep retried attempts' logs readable in order

## 0.11.0 {#v0-11-0}

Released 2026-09-15.

### Features

- enhance test data, docs, doc-site

## 0.10.0 {#v0-10-0}

Released 2026-09-10.

### Features

- XML bodies and data contracts in Precept.Api

## 0.9.0 {#v0-9-0}

Released 2026-09-10.

No changes. The version number was consumed by a push that reached `main` by mistake and was
reverted; the packages published as 0.9.0 are the 0.8.0 code and are unlisted on NuGet.org.

## 0.8.0 {#v0-8-0}

Released 2026-09-10.

### Features

- Introduce run timeout configuration and enhance timeout handling

## 0.7.0 {#v0-7-0}

Released 2026-09-09.

### Features

- new package - Precept.Files with XML, JSON, CSV handling and various improvements / fixes

## 0.6.0 {#v0-6-0}

Released 2026-09-02.

### Features

- publish a JSON schema and a full settings reference for precept.json

## 0.5.1 {#v0-5-1}

Released 2026-09-02.

### Fixes

- update console logging settings to improve error tracking and reduce noise

## 0.5.0 {#v0-5-0}

Released 2026-09-01.

### Features

- add Precept.Screenplay, broaden the browser module, and build TRX reporting in

## 0.4.1 {#v0-4-1}

Released 2026-08-16.

### Fixes

- point the package project url at the documentation site

## 0.4.0 {#v0-4-0}

Released 2026-08-16.

### Features

- module owned settings

## 0.3.0 {#v0-3-0}

Released 2026-08-15.

### Features

- precept mcp server

## 0.2.0 {#v0-2-0}

Released 2026-08-15.

### Features

- reporting api and few integrations and fix various issues

## 0.1.3 {#v0-1-3}

Released 2026-08-13.

### Fixes

- leave build configurations to the project, stop scaffolding metadata onto every file in a consumer project

## 0.1.2 {#v0-1-2}

Released 2026-08-13.

### Fixes

- **templates**: enable implicit usings so scaffolded projects compile

## 0.1.1 {#v0-1-1}

Released 2026-08-13.

### Fixes

- **containers**: resolve the patched SSH.NET to clear NU1903

## 0.1.0 {#v0-1-0}

The first release. Written by hand, because there is no earlier release to describe the difference
from; every entry after this one is generated.

Precept is a .NET 10 test automation framework built directly on Microsoft.Testing.Platform, with
Gherkin authoring through a Reqnroll generator plugin.

### Packages

- **`Precept.TestPlatform`** — the runner. Discovery, parallel scheduling by declaring class, retry,
  timeouts, per-test DI scopes, TRX and Azure DevOps reporting. A test project starts here and needs
  no `Main` and no `OutputType`.
- **`Precept.Core`** — attributes, `PreceptTestContext`, settings and environment overlays, outcome
  exceptions, and the assertion engine: `await Assert.That(x).ToBeSomethingAsync(y)`, with `.Not`,
  `.Within`, `.Because`, `Assert.Eventually` and `Assert.MultipleAsync` supplied once by the runner
  so a new assertion is a single extension method.
- **`Precept.Reqnroll`** — `.feature` files compile to Precept test classes, with "Go to test"
  landing in the feature file rather than the code-behind.
- **`Precept.Api`** — a fluent HTTP client and response assertions, logged into the test report.
- **`Precept.Web`** — Playwright browser automation isolated per scenario, with screenshot, trace and
  video capture on failure.
- **`Precept.Data`** — provider-agnostic ADO.NET access for seeding and asserting.
- **`Precept.TestData`** — environment-specific data sets, dynamic values, factories that clean up
  after themselves, and pooled records leased to one test at a time.
- **`Precept.Grpc`** — pooled channels, typed clients, and assertions over status codes, deadlines
  and streaming.
- **`Precept.Containers`** — Docker-backed dependencies for a run, via Testcontainers.
- **`Precept.Templates`** — `dotnet new precept-web` and `dotnet new precept-web-reqnroll`.

Every package carries Source Link and ships `.snupkg` symbols.

<!-- /generated -->
