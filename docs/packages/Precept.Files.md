# Precept.Files

Excel and XML files for Precept tests: a workbook written from a data table or a query result, a row
appended to a sheet the system under test already has, a sheet read back as rows, and XML built,
queried by XPath, changed in place and validated against a schema — every file a test writes landing
in its artifacts and attached to its result.

```bash
dotnet add package Precept.Files
```

```csharp
services.AddPreceptFiles();
```

```csharp
// A Reqnroll DataTable's rows in, a spreadsheet out — the package never references Reqnroll:
// a row is anything dictionary-shaped, or an object whose properties are the columns.
var path = await Excel.WriteAsync("clients.xlsx", table.Rows, sheet: "Clients");

// A row appended under the columns the sheet already has, whatever their order:
using var export = Excel.Open("export.xlsx");
export.Sheet("Clients").AddRow(new { Name = "Acme", Email = "acme@example.test" });
await export.SaveAsync();

await Assert.That(export.Sheet("Clients")).ToContainRowsAsync(table.Rows);

var order = Xml.Load("order.xml").WithDefaultNamespace("o");
await Assert.That(order).ToHaveValueAsync("/o:order/o:status", "accepted");
```

A bare file name is written into the running test's artifact directory — unique to the test, and one
step from every report — and read from there first, then from beside the test binary. The ClosedXML
worksheet and the `XDocument` underneath are one property away, so nothing the libraries can do is
out of reach.

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test automation framework.
Full documentation: [files](https://autom3tion.github.io/precept-docs/files.html#files) ·
[Excel](https://autom3tion.github.io/precept-docs/files.html#excel) ·
[XML](https://autom3tion.github.io/precept-docs/files.html#xml) ·
[where files go](https://autom3tion.github.io/precept-docs/files.html#where-files-go)
