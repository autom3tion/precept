# Why Precept

Precept exists because end-to-end tests are not large unit tests. They need other things from a
framework, and many teams end up building those things themselves. This page says what they are, where
the ideas in Precept come from, and when you should use something else.

## What end-to-end tests need

An end-to-end test drives a real application: it calls its API, clicks through its pages, and looks in its
database. That makes it different from a unit test in ways a framework can help with.

| End-to-end tests | So Precept has |
| --- | --- |
| Run against several environments, each with its own addresses and accounts. | [An overlay file for each environment](environments.md), and [test data](test-data.md) that follows it. |
| Fail for reasons outside the code, such as a slow or restarting service. | [Retries](execution-model.md#retries) that keep the log and files of every attempt, so a test that needed one still shows it. |
| Are slow, and share an application with each other. | [Limits on what runs at the same time](execution-model.md), for the run and for single classes. |
| Are hard to reproduce once they have failed. | [A screenshot, a trace and a log](artifacts-and-logging.md) kept with the failed test. |
| Need users, orders and services before they can start. | [Factories and shared accounts](test-data.md) that clean up after themselves, and [containers](containers.md). |
| Are read by people who did not write them. | [Reports](reporting.md) to ReportPortal, Teams and Azure DevOps, [a local dashboard](dashboard.md), and optional Gherkin. |

These parts share one set of settings, one log for each test, and one way to write an assertion.

## Where the ideas come from

**[TUnit](https://tunit.dev/docs/intro)** showed how a modern .NET test framework can look. It is built on
Microsoft.Testing.Platform, its assertions are awaited, and its tests run in parallel by default.
Precept is built on the same platform and awaits its assertions too.

They differ in two ways. Precept runs classes in parallel, but the tests of one class one after another
unless you [change that](execution-model.md). And TUnit
[finds tests at compile time](https://tunit.dev/docs/comparison/framework-differences), while Precept
finds them when the run starts.

**SpecFlow** brought Gherkin to many .NET teams. It
[reached its end of life](https://reqnroll.net/news/2025/01/specflow-end-of-life-has-been-announced/) on
31 December 2024. [Reqnroll](https://reqnroll.net) carries on from it, and Precept uses Reqnroll to compile
`.feature` files. Feature files and step definitions written for SpecFlow
[move over](migrating.md#specflow-and-reqnroll) with little change.

**SpecRun**, also known as SpecFlow+ Runner, was a runner made for such suites. It ran scenarios on several
threads and retried the ones that failed. Precept does both. SpecRun could also order tests by their earlier results, which Precept does
not do.

## When to use something else

- **For unit tests.** If your tests call your own classes and finish in milliseconds, a general test
  framework such as TUnit, xUnit or NUnit is the better choice. Precept has nothing to add there. Both kinds can live
  in one solution, in separate projects.
- **Below .NET 10.** A Precept test project targets .NET 10. The application it tests can run on anything.
- **For load tests.** Precept runs each test to see whether it passes, not how many users a system can take.

## Next

[Install Precept](installing.md), or [create a suite from a template](project-templates.md). If you already
have a suite, see [Migrating to Precept](migrating.md).
