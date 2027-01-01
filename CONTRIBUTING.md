# Contributing

A small fix can go straight to a pull request. Open an issue first for anything larger. A security problem
goes neither way: see [SECURITY.md](SECURITY.md).

1. Install a stable .NET 10 SDK.
2. Read the page in [`docs/architecture`](docs/architecture/README.md) for the area you are changing. If the
   behaviour changes, update the page in [`docs/site`](docs/site) that describes it.
3. Run `eng/check.sh`. It runs what CI checks, in about a minute.
4. Title the pull request as a [Conventional Commit](https://www.conventionalcommits.org), such as
   `fix(web): wait for the trace to flush`. The title decides the next version and is published in the
   changelog. [Releasing](docs/architecture/releasing.md#how-the-version-is-decided) lists the types.

[AGENTS.md](AGENTS.md) has the commands and the rules for every change.
