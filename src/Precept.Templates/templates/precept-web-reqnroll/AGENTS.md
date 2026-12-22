# Tests

This suite runs on Precept, a .NET 10 test framework. Its documentation, for agents:
https://autom3tion.github.io/precept-docs/llms.txt

- Before writing a test, read `precept.json`, the `IPreceptStartup` class and one test in the same
  area. Match what is there: C# or Gherkin, page objects or screenplay, the tags in use.
- Look an API up, do not guess it: ask the `precept` MCP server (`precept_explain_module`) or read
  the documentation.
- Make every test `async Task` and await every assertion: `await Assert.That(x).ToBeEqualAsync(y)`.
  Without the `await` the test passes whatever the value is.
- For something that takes time, use `await Assert.Eventually(() => …)`. Never add a sleep.
- Reach the system through `Rest`, `Browser`, `Db`, `TestData` and `Rpc`. Do not construct a client,
  browser or connection.
- List tests with `dotnet run --project <dir> -- --list-tests`. Run some of them with
  `--precept-filter "smoke and not wip"`. A filter must not start with `@`.
- Before writing a Gherkin step or its definition, build, and look the sentence up with
  `precept_find_steps`. Use an existing step when it means the same.
- If a run needs credentials, call `precept_explain_secrets` and use the command it gives. Do not
  open the file and do not ask for the values.
- After a run, call `precept_read_results` for what failed, and again with a test's name for its log.
- After a fix, run the suite again and call `precept_read_results` with `compareTo: "previous"`. A test
  that did not run is not fixed.
- When a test fails, find the cause. Do not hide it with a retry, a longer timeout, less
  parallelism or a changed expected value. Report a product bug as one.
- Finish by running what you changed, and report the result as it was.
