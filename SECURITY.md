# Security

## Reporting a vulnerability

Use **[Report a vulnerability](https://github.com/autom3tion/precept/security/advisories/new)** on this
repository's Security tab. Only the maintainers see the report. Please do not open an issue or a pull
request for it, because both are public.

Say in the report:

- which package and version it is about
- what an attacker can do, and what they need for it
- how to reproduce it

## Which versions are fixed

A fix goes into the latest release. Older versions do not get one of their own.

## Before you report

Two things are as intended:

- **Traces, HAR files and logs can hold credentials.** They record what the browser and the API client
  sent. [What to do about it](https://autom3tion.github.io/precept-docs/browser-recordings.html#traces-and-hars-hold-credentials)
  is in the documentation.
- **The dashboard runs the projects you add to it.** It is made for your own machine, and
  [its security page](https://autom3tion.github.io/precept-docs/dashboard-security.html#security) says
  what protects it. A way around that protection is a vulnerability, so please report it.
