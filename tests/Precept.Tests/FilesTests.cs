using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Precept.Files;

namespace Precept.Tests;

/// <summary>
/// Precept.Files: Excel workbooks and XML documents, in and out. The rows come in through a fake of
/// Reqnroll's <c>DataTableRow</c> — an <c>IDictionary&lt;string, string&gt;</c> — because that is the
/// shape the package exists to take without referencing Reqnroll, and the files are written through
/// a real test context so that the artifact directory and the attachment are the ones a suite gets.
/// </summary>
[TestSuite("Precept.Files")]
[TestCategory("files")]
public class FilesTests
{
    // ---------------------------------------------------------------------------------------
    // Excel: writing
    // ---------------------------------------------------------------------------------------

    [Test("A data table becomes a sheet with the table's columns, typed cells and an attachment")]
    public async Task TableBecomesASheet()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var path = await Excel.WriteAsync("clients.xlsx", Table(
                ["Name", "Id", "Active", "Joined", "Balance"],
                ["Acme", "007", "true", "2026-03-01", "12.50"],
                ["Globex", "42", "false", "2026-03-02T09:30:00", "-3"]));

            Check.True(path.StartsWith(context.ArtifactDirectory, StringComparison.Ordinal), "a bare name lands in the test's artifact directory");
            Check.True(File.Exists(path), "and the workbook is there");
            Check.True(context.Artifacts.Any(artifact => artifact.Path == path), "and attached to the test");

            var rows = Excel.Read(path);
            Check.Equal(2, rows.Count, "one row per table row");
            Check.Equal("Acme", rows[0]["name"], "columns are read back case-insensitively");
            Check.Equal("007", rows[0]["Id"], "a value with leading zeros stays text");
            Check.Equal(42.0, rows[1]["Id"], "a plain integer becomes a numeric cell");
            Check.Equal(true, rows[0]["Active"], "true becomes a boolean cell");
            Check.Equal(new DateTime(2026, 3, 1), rows[0]["Joined"], "an ISO date becomes a date cell");
            Check.Equal(new DateTime(2026, 3, 2, 9, 30, 0), rows[1]["Joined"], "with a time when it has one");
            Check.Equal(12.5, rows[0]["Balance"], "a decimal becomes a number");
            Check.Equal(-3.0, rows[1]["Balance"], "so does a negative one");
        }
    }

    [Test("Type inference can be switched off, and every cell is then the text it was")]
    public async Task InferenceIsASetting()
    {
        var (_, scope) = EnterTest(files => files.InferCellTypes = false);

        using (scope)
        {
            var path = await Excel.WriteAsync("raw.xlsx", Table(["Id"], ["42"]));

            Check.Equal("42", Excel.Read(path)[0]["Id"], "text in, text out");
        }
    }

    [Test("Objects become rows with a column per property, and read back as objects")]
    public async Task ObjectsRoundTrip()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var path = await Excel.WriteAsync("vehicles.xlsx",
            [
                new Vehicle { Registration = "AB12 CDE", Seats = 5, Price = 19999.99m, Registered = new DateOnly(2024, 6, 1), Kind = VehicleKind.Van },
                new Vehicle { Registration = "XY99 ZZZ", Seats = 2, Price = 0m, Registered = new DateOnly(2020, 1, 15), Kind = VehicleKind.Car, Notes = "trade-in" },
            ]);

            using var workbook = Excel.Open(path);
            var sheet = workbook.Sheet();

            Check.Equal("Registration, Seats, Price, Registered, Kind, Notes", string.Join(", ", sheet.Columns), "properties in declaration order");

            var vehicles = sheet.Rows<Vehicle>();
            Check.Equal(2, vehicles.Count, "one object per row");
            Check.Equal("AB12 CDE", vehicles[0].Registration, "text");
            Check.Equal(5, vehicles[0].Seats, "a number read back as the int the property is");
            Check.Equal(19999.99m, vehicles[0].Price, "and as a decimal");
            Check.Equal(new DateOnly(2024, 6, 1), vehicles[0].Registered, "a date cell into a DateOnly");
            Check.Equal(VehicleKind.Van, vehicles[0].Kind, "text into an enum");
            Check.Equal(null, vehicles[0].Notes, "a blank cell is null");
            Check.Equal("trade-in", vehicles[1].Notes, "and a filled one is its text");
        }
    }

    [Test("A list of dictionaries is read by its keys, not by Dictionary's properties")]
    public async Task DictionariesAreRowsNotObjects()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var rows = new List<Dictionary<string, object?>>
            {
                new() { ["Sku"] = "A1", ["Quantity"] = 2 },
                new() { ["Sku"] = "B2", ["Quantity"] = null },
            };

            var path = await Excel.WriteAsync("lines.xlsx", rows);

            using var workbook = Excel.Open(path);
            Check.Equal("Sku, Quantity", string.Join(", ", workbook.Sheet().Columns), "the keys are the columns");
            Check.Equal(null, workbook.Sheet().Rows()[1]["Quantity"], "and a null value is a blank cell");
        }
    }

    [Test("A sequence of single values has no columns, and says so")]
    public void ScalarsAreRefused()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            using var workbook = Excel.New();

            var failure = Check.Throws<ArgumentException>(
                () => workbook.Sheet().AddRows(["a", "b"]),
                "strings have no columns");

            Check.Contains("AddRow(cell, cell, ...)", failure.Message, "and the message says what to do instead");
        }
    }

    [Test("A header can be laid out first, with positional rows under it")]
    public async Task HeaderThenPositionalRows()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            using var workbook = Excel.New();
            workbook.Sheet("Orders")
                .Header("Id", "Total", "Placed")
                .AddRow(1, 42.5m, new DateTime(2026, 1, 5))
                .AddRow(2, null, null);

            var path = await workbook.SaveAsync("orders.xlsx");

            var rows = Excel.Read(path, "Orders");
            Check.Equal(2, rows.Count, "two rows");
            Check.Equal(42.5, rows[0]["Total"], "under the second column");
            Check.Equal(new DateTime(2026, 1, 5), rows[0]["Placed"], "a DateTime is a date cell");
            Check.Equal(null, rows[1]["Total"], "a null is a blank cell");

            var failure = Check.Throws<InvalidOperationException>(
                () => workbook.Sheet("Orders").Header("Other"),
                "a header cannot be laid over a sheet that has one");
            Check.Contains("already has a header", failure.Message, "the reason");
        }
    }

    [Test("A single value added as a row is one positional cell, not a column named nothing")]
    public void SingleValueIsPositional()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            using var workbook = Excel.New();
            var sheet = workbook.Sheet().Header("Id", "Name").AddRow("only");

            Check.Equal("Id, Name", string.Join(", ", sheet.Columns), "the header is untouched");
            Check.Equal("only", sheet.Value("A2"), "and the value sits in the first cell of the next row");

            var failure = Check.Throws<ArgumentException>(
                () => workbook.Sheet("T").AddRows(new[] { new[] { "a", "b" } }),
                "a grid of strings is neither dictionaries nor objects");
            Check.Contains("AddRow(cell, cell, ...)", failure.Message, "and is told what to use");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Excel: appending to what the system under test produced
    // ---------------------------------------------------------------------------------------

    [Test("A row added to an existing sheet goes under the columns it names, in the sheet's order")]
    public async Task AppendingMatchesColumnsByName()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var path = await Excel.WriteAsync("existing.xlsx", Table(
                ["Id", "First name", "Email"],
                ["1", "Ada", "ada@example.test"]));

            using (var workbook = Excel.Open(path))
            {
                workbook.Sheet()
                    .AddRow(new { Email = "grace@example.test", FirstName = "Grace", Id = 2, Country = "US" })
                    .AddRow(new Dictionary<string, string> { ["first_name"] = "Linus" });

                await workbook.SaveAsync();
            }

            using var reread = Excel.Open(path);
            var sheet = reread.Sheet();

            Check.Equal("Id, First name, Email, Country", string.Join(", ", sheet.Columns), "a column the header lacked is added on the right, the rest keep their place");
            Check.Equal(3, sheet.RowCount, "the original row and the two added");

            var rows = sheet.Rows();
            Check.Equal("Grace", rows[1]["First name"], "FirstName matched 'First name'");
            Check.Equal(2.0, rows[1]["Id"], "in the sheet's column order, not the object's");
            Check.Equal("US", rows[1]["Country"], "the new column has the value");
            Check.Equal("Linus", rows[2]["First name"], "and first_name matched it too");
            Check.Equal(null, rows[2]["Id"], "with the columns it did not name left blank");
            Check.Equal(null, rows[0]["Country"], "and the original row blank in the new one");
        }
    }

    [Test("Saving without a name writes back where the workbook was opened, and a workbook never on disk refuses")]
    public async Task SaveTargets()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var path = await Excel.WriteAsync("target.xlsx", Table(["A"], ["1"]));

            using var opened = Excel.Open(path);
            Check.Equal(path, opened.Path, "an opened workbook knows where it came from");
            Check.Equal(path, await opened.SaveAsync(), "and saves back there");

            using var fresh = Excel.New();
            var failure = await Check.ThrowsAsync<InvalidOperationException>(
                () => fresh.SaveAsync(),
                "nowhere to save to");
            Check.Contains("needs a file name", failure.Message, "the reason");
        }
    }

    [Test("A workbook can travel as bytes, for a request body")]
    public void BytesRoundTrip()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            using var workbook = Excel.New();
            workbook.Sheet("S").AddRow(new { X = 1 });

            using var reopened = Excel.Open(workbook.ToBytes());
            Check.Equal(1.0, reopened.Sheet("S").Value("A2"), "what was written is what is read");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Excel: where files are
    // ---------------------------------------------------------------------------------------

    [Test("A relative file that is nowhere says where it looked")]
    public void MissingFileNamesThePlaces()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var failure = Check.Throws<FileNotFoundException>(() => Excel.Open("nowhere.xlsx"), "nothing there");

            Check.Contains(context.ArtifactDirectory, failure.Message, "the test's artifact directory");
            Check.Contains(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), failure.Message, "beside the test binary");
            Check.Contains("CopyToOutputDirectory", failure.Message, "and the usual reason a fixture is missing");
        }
    }

    [Test("A file beside the test binary is found by its bare name")]
    public async Task FixtureBesideTheBinaryIsFound()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, $"fixture-{Guid.NewGuid():N}.xlsx");

            try
            {
                using (var workbook = Excel.New())
                {
                    workbook.Sheet().AddRow(new { Found = "yes" });
                    await workbook.SaveAsync(fixture);
                }

                Check.Equal("yes", Excel.Read(Path.GetFileName(fixture))[0]["Found"], "resolved beside the binary");
            }
            finally
            {
                File.Delete(fixture);
            }
        }
    }

    [Test("Attachment can be switched off")]
    public async Task AttachmentIsASetting()
    {
        var (context, scope) = EnterTest(files => files.AttachWrittenFiles = false);

        using (scope)
        {
            await Excel.WriteAsync("quiet.xlsx", Table(["A"], ["1"]));

            Check.Equal(0, context.Artifacts.Count, "written, not attached");
        }
    }

    [Test("Used in a test without being registered, the module says how to register it")]
    public async Task UnregisteredModuleNamesItsRegistration()
    {
        var context = new PreceptTestContext(
            "files-1", "a files test", "Precept.Tests.FilesTests", "Unregistered", [],
            new ServiceCollection().BuildServiceProvider(), CancellationToken.None);

        using (PreceptTestContext.Enter(context))
        {
            var failure = await Check.ThrowsAsync<InvalidOperationException>(
                () => Excel.WriteAsync("x.xlsx", Table(["A"], ["1"])),
                "AddPreceptFiles was never called");

            Check.Contains("AddPreceptFiles", failure.Message, "the call to add to IPreceptStartup");
        }
    }

    [Test("Every entry point fails the same way when the module is not registered")]
    public void UnregisteredModuleFailsAtTheFirstTouch()
    {
        // Reads used to work until the first save while a CSV failed at once, so where a suite
        // found out depended on which file type a step happened to touch first. Now it is the
        // first thing any step does with the module, whichever that is, with one message.
        var context = new PreceptTestContext(
            "files-2", "a files test", "Precept.Tests.FilesTests", "UnregisteredEntryPoints", [],
            new ServiceCollection().BuildServiceProvider(), CancellationToken.None);

        (string Name, Action Touch)[] entryPoints =
        [
            ("Excel.New", () => Excel.New()),
            ("Excel.Open(stream)", () => Excel.Open(new MemoryStream())),
            ("Csv.New", () => Csv.New()),
            ("Csv.Parse", () => Csv.Parse("a,b")),
            ("Json.New", () => Json.New()),
            ("Json.Parse", () => Json.Parse("{}")),
            ("Json.Array", () => Json.Array(Table(["A"], ["1"]))),
            ("Xml.New", () => Xml.New("root")),
            ("Xml.Parse", () => Xml.Parse("<root />")),
            ("Xml.Elements", () => Xml.Elements("row", Table(["A"], ["1"]))),
        ];

        using (PreceptTestContext.Enter(context))
        {
            foreach (var (name, touch) in entryPoints)
            {
                var failure = Check.Throws<InvalidOperationException>(touch, $"{name} was used before AddPreceptFiles");
                Check.Contains("AddPreceptFiles", failure.Message, $"{name} names the registration to add");
            }
        }
    }

    [Test("Outside a test the module still works, with defaults, into the current directory")]
    public async Task OutsideATestDefaultsApply()
    {
        Check.True(PreceptTestContext.Current is not null, "this suite runs on Precept, so a context is ambient here");

        // A workbook used from a run-level hook has no test to belong to and no container to have
        // registered the module: it has to work anyway, and it does so with the defaults.
        var name = $"hook-{Guid.NewGuid():N}.xlsx";
        var (path, rows) = await OutsideAnyTestAsync(async () =>
        {
            var written = await Excel.WriteAsync(name, Table(["A"], ["1"]));
            return (written, Excel.Read(name));
        });

        try
        {
            Check.Equal(Path.GetFullPath(name), path, "relative to the current directory");
            Check.Equal(1.0, rows[0]["A"], "with types inferred");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---------------------------------------------------------------------------------------
    // Excel: assertions
    // ---------------------------------------------------------------------------------------

    [Test("A sheet is asserted against a data table by the text of its cells")]
    public async Task SheetAssertions()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var path = await Excel.WriteAsync("export.xlsx", Table(
                ["Id", "Name", "Balance", "Joined"],
                ["1", "Acme", "12.50", "2026-03-01"],
                ["2", "Globex", "3", "2026-03-02"]), sheet: "Clients");

            using var workbook = Excel.Open(path);
            var sheet = workbook.Sheet("Clients");

            await Assert.That(workbook).ToHaveSheetAsync("clients");
            await Assert.That(workbook).Not.ToHaveSheetAsync("Orders");
            await Assert.That(sheet).ToHaveRowCountAsync(2);
            await Assert.That(sheet).ToHaveColumnsAsync("name", "balance");
            await Assert.That(sheet).ToHaveValueAsync("C2", "12.5");
            await Assert.That(sheet).ToHaveValueAsync("D3", "2026-03-02");
            await Assert.That(sheet).ToContainRowAsync(new { Name = "Acme", Balance = "12.500" });
            await Assert.That(sheet).ToContainRowsAsync(Table(["ID", "balance"], ["1", "12.5"], ["2", "3.0"]));
            await Assert.That(sheet).Not.ToContainRowAsync(new { Name = "Initech" });

            var missing = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(sheet).ToContainRowsAsync(Table(["Name"], ["Acme"], ["Initech"])),
                "one of the two is not there");

            Check.Contains("Initech", missing.Message, "the row that was missing");
            Check.Contains("2 row(s)", missing.Message, "and what the sheet had");
            Check.Contains("Globex", missing.Message, "row by row");

            var columns = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(sheet).ToHaveColumnsAsync("Name", "Email"),
                "no email column");

            Check.Contains("\"Email\"", columns.Message, "what was wanted");
            Check.Contains("\"Balance\"", columns.Message, "and what was there");
        }
    }

    // ---------------------------------------------------------------------------------------
    // XML
    // ---------------------------------------------------------------------------------------

    [Test("A document answers XPath for values, elements and counts")]
    public void XPathReads()
    {
        using var _ = EnterTest().Scope;
        var order = Xml.Parse("""
            <order id="42">
              <line sku="A1" quantity="2"/>
              <line sku="B2" quantity="1"/>
              <note>  rush  </note>
            </order>
            """);

        Check.Equal("42", order.Value("/order/@id"), "an attribute");
        Check.Equal("  rush  ", order.Value("//note"), "an element's text, untouched");
        Check.Equal("A1, B2", string.Join(", ", order.Values("//line/@sku")), "every match in document order");
        Check.Equal("2", order.Value("count(//line)"), "a function result");
        Check.Equal(2, order.Count("//line"), "counted");
        Check.Equal("B2", order.Element("//line[2]")?.Attribute("sku")?.Value, "an element, as an XElement");
        Check.Equal(null, order.Value("//missing"), "nothing selected is null, not an exception");
        Check.False(order.Exists("//missing"), "and does not exist");

        var invalid = Check.Throws<ArgumentException>(() => order.Value("//["), "not an XPath");
        Check.Contains("not a valid XPath", invalid.Message, "said plainly");
    }

    [Test("Prefixes the document declares work as they stand; a default namespace is bound on request")]
    public void Namespaces()
    {
        using var _ = EnterTest().Scope;
        var envelope = Xml.Parse("""
            <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
              <soap:Body>
                <order xmlns="urn:acme:orders"><id>7</id></order>
              </soap:Body>
            </soap:Envelope>
            """);

        Check.Equal(1, envelope.Count("//soap:Body"), "a declared prefix needs no registration");
        Check.Equal(null, envelope.Value("//order/id"), "an unprefixed path cannot see the default namespace");
        Check.Equal("7", envelope.WithNamespace("o", "urn:acme:orders").Value("//o:order/o:id"), "a bound prefix can");

        var order = Xml.Parse("""<order xmlns="urn:acme:orders"><id>7</id></order>""");
        Check.Equal("7", order.WithDefaultNamespace("x").Value("/x:order/x:id"), "the root's default namespace, bound by one call");

        var plain = Xml.Parse("<order/>");
        var failure = Check.Throws<InvalidOperationException>(() => plain.WithDefaultNamespace("x"), "nothing to bind");
        Check.Contains("declares no default namespace", failure.Message, "the reason");

        var silent = Check.Throws<InvalidOperationException>(() => order.Set("/order/id", "8"), "selects nothing");
        Check.Contains("WithDefaultNamespace", silent.Message, "and the message names the usual cause");
    }

    [Test("A document is changed in place: values set, content added, nodes removed")]
    public void Edits()
    {
        using var _ = EnterTest().Scope;
        var order = Xml.Parse("""<order id="1"><status>new</status><line sku="A1"/></order>""");

        order.Set("/order/@id", 2)
             .Set("//status", "accepted")
             .Add("/order", new System.Xml.Linq.XElement("note", "rush"))
             .Add("/order", Xml.Elements("line", Table(["sku", "Unit price"], ["B2", "3.50"])))
             .Remove("//line[@sku='A1']");

        Check.Equal("2", order.Value("/order/@id"), "an attribute set from a number");
        Check.Equal("accepted", order.Value("//status"), "an element set");
        Check.Equal("rush", order.Value("//note"), "an element added");
        Check.Equal("B2", order.Value("//line/sku"), "elements built from a table, added");
        Check.Equal("3.50", order.Value("//line/Unitprice"), "a column with a space becomes a legal element name");
        Check.Equal(1, order.Count("//line"), "and the original line removed");

        var missing = Check.Throws<InvalidOperationException>(() => order.Remove("//nothing"), "removing nothing is a mistake, not a no-op");
        Check.Contains("selects nothing", missing.Message, "the reason");
    }

    [Test("A document's text keeps its declaration and says UTF-8, which is what the file is")]
    public async Task TextIsUtf8()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var declared = Xml.Parse("""<?xml version="1.0" encoding="utf-8"?><order><note>café</note></order>""");

            Check.Contains("encoding=\"utf-8\"", declared.ToText(), "not the UTF-16 a StringWriter would claim");
            Check.False(Xml.New("order").ToText().Contains("<?xml", StringComparison.Ordinal), "and no declaration is invented");

            var path = await declared.SaveAsync("declared.xml");
            Check.Equal("café", Xml.Load(path).Value("//note"), "read back as written");
        }
    }

    [Test("Elements from rows can carry the columns as attributes, and content added to several parents is copied")]
    public void ElementsAsAttributes()
    {
        using var _ = EnterTest().Scope;
        var lines = Xml.Elements("line", Table(["sku", "quantity"], ["A1", "2"], ["B2", "1"]), asAttributes: true);

        Check.Equal(2, lines.Count, "one per row");
        Check.Equal("A1", lines[0].Attribute("sku")?.Value, "as an attribute");

        var orders = Xml.Parse("<orders><order id='1'/><order id='2'/></orders>")
            .Add("//order", lines);

        Check.Equal(4, orders.Count("//line"), "both orders got both lines: the second parent gets copies");
    }

    [Test("A document built from a table is saved into the artifacts and attached")]
    public async Task BuildAndSave()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var import = Xml.New("clients")
                .Add("/clients", Xml.Elements("client", Table(["Name", "Email"], ["Acme", "acme@example.test"])));

            var path = await import.SaveAsync("clients.xml");

            Check.True(path.StartsWith(context.ArtifactDirectory, StringComparison.Ordinal), "in the test's artifact directory");
            Check.True(context.Artifacts.Any(artifact => artifact.Path == path), "and attached");

            var text = await File.ReadAllTextAsync(path);
            Check.Contains("  <client>", text, "indented");
            Check.Contains("<Email>acme@example.test</Email>", text, "with the cells as elements");

            var reloaded = Xml.Load("clients.xml");
            Check.Equal("Acme", reloaded.Value("//client/Name"), "found by its bare name in the artifact directory");
            Check.Equal(path, reloaded.Path, "and it knows where it is");
        }
    }

    [Test("XML assertions read through XPath and explain a namespace that hides everything")]
    public async Task XmlAssertions()
    {
        using var _ = EnterTest().Scope;
        var confirmation = Xml.Parse("""
            <!-- a comment -->
            <confirmation   order="42">
              <status>accepted</status>
              <line sku="A1"/><line sku="B2"/>
            </confirmation>
            """);

        await Assert.That(confirmation).ToHaveNodeAsync("//status");
        await Assert.That(confirmation).Not.ToHaveNodeAsync("//error");
        await Assert.That(confirmation).ToHaveCountAsync("//line", 2);
        await Assert.That(confirmation).ToHaveValueAsync("/confirmation/@order", 42);
        await Assert.That(confirmation).ToHaveValueAsync("//status", "accepted");
        await Assert.That(confirmation).ToBeEquivalentToAsync("""
            <confirmation order="42"><status>accepted</status><line sku="A1"/><line sku="B2"/></confirmation>
            """);

        var different = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(confirmation).ToBeEquivalentToAsync("<confirmation order=\"43\"/>"),
            "not the same document");
        Check.Contains("Expected:", different.Message, "both documents are shown");
        Check.Contains("order=\"43\"", different.Message, "the expected one");
        Check.Contains("<status>accepted</status>", different.Message, "and the actual one");

        var wrong = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(confirmation).ToHaveValueAsync("//status", "rejected"),
            "accepted is not rejected");
        Check.Contains("\"accepted\"", wrong.Message, "what was there");

        var hidden = Xml.Parse("""<order xmlns="urn:acme:orders"><id>7</id></order>""");
        var nothing = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(hidden).ToHaveValueAsync("/order/id", "7"),
            "the default namespace hides it");
        Check.Contains("WithDefaultNamespace", nothing.Message, "and the failure says so");
    }

    [Test("A document is validated against a schema, with the errors in the failure")]
    public async Task SchemaValidation()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var schema = await Xml.Parse("""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
                  <xs:element name="order">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="id" type="xs:integer"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                </xs:schema>
                """).SaveAsync("order.xsd");

            var valid = Xml.Parse("<order><id>7</id></order>");
            var invalid = Xml.Parse("<order><id>seven</id><extra/></order>");

            Check.Equal(0, valid.SchemaErrors("order.xsd").Count, "a valid document has no errors");
            Check.True(invalid.SchemaErrors(schema).Count > 0, "an invalid one has some");

            await Assert.That(valid).ToBeValidAgainstAsync("order.xsd");
            await Assert.That(invalid).Not.ToBeValidAgainstAsync("order.xsd");

            var failure = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(invalid).ToBeValidAgainstAsync("order.xsd"),
                "seven is not an integer");

            Check.Contains("error(s)", failure.Message, "how many");
            Check.Contains("seven", failure.Message, "and which");
        }
    }

    // ---------------------------------------------------------------------------------------
    // CSV
    // ---------------------------------------------------------------------------------------

    [Test("A data table becomes a CSV file, RFC 4180 quoted, and reads back as the same rows")]
    public async Task TableBecomesCsv()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var path = await Csv.WriteAsync("clients.csv", Table(
                ["Name", "Note", "Id"],
                ["Acme, Inc.", "says \"hi\"", "007"],
                ["Globex", "two\nlines", " padded "]));

            Check.True(context.Artifacts.Any(artifact => artifact.Path == path), "attached to the test");

            var text = await File.ReadAllTextAsync(path);
            Check.Contains("Name,Note,Id\r\n", text, "the header, CRLF-terminated");
            Check.Contains("\"Acme, Inc.\",\"says \"\"hi\"\"\",007", text, "a delimiter and quotes are quoted and doubled; digits stay as they are");
            Check.Contains("\"two\nlines\"", text, "a line break is quoted");
            Check.Contains("\" padded \"", text, "and so is surrounding whitespace, which would otherwise be lost to a trimming reader");

            var rows = Csv.Read(path);
            Check.Equal(2, rows.Count, "two rows");
            Check.Equal("Acme, Inc.", rows[0]["name"], "unquoted, case-insensitive");
            Check.Equal("says \"hi\"", rows[0]["Note"], "the doubled quote undone");
            Check.Equal("007", rows[0]["Id"], "text in, text out: CSV has no types");
            Check.Equal("two\nlines", rows[1]["Note"], "the line break kept");
        }
    }

    [Test("A CSV reader takes any delimiter, a BOM, either line ending and a ragged row")]
    public void CsvReaderIsForgiving()
    {
        var (_, scope) = EnterTest(files => files.CsvDelimiter = ";");

        using (scope)
        {
            var file = Csv.Parse("\uFEFFId;Name\r\n1;Ada\n2;Grace;extra\n\n3;\n");

            Check.Equal(";", file.Delimiter, "the setting's delimiter");
            Check.Equal("Id, Name, Column3", string.Join(", ", file.Columns), "a cell past the header names a column by position");
            Check.Equal(3, file.RowCount, "a blank line is not a row, and a trailing empty field is a field");
            Check.Equal("Ada", file.Rows()[0]["Name"], "the BOM did not reach the first column name");
            Check.Equal("extra", file.Rows()[1]["Column3"], "the ragged cell is readable");
            Check.Equal("", file.Rows()[2]["Name"], "and the empty trailing field is empty");

            var tabbed = Csv.Parse("a\tb\n1\t2", delimiter: "\t");
            Check.Equal("2", tabbed.Rows()[0]["b"], "a tab named on the call wins over the setting");
        }
    }

    [Test("A row appended to an existing CSV goes under its columns, and the file is asserted on like a sheet")]
    public async Task CsvAppendAndAssert()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var path = await Csv.WriteAsync("export.csv", Table(["Id", "First name"], ["1", "Ada"]));

            var file = Csv.Open(path);
            file.AddRow(new { FirstName = "Grace", Id = 2, Country = "US" });
            await file.SaveAsync();

            var reread = Csv.Open("export.csv");
            Check.Equal("Id, First name, Country", string.Join(", ", reread.Columns), "the new column on the right");
            Check.Equal("Grace", reread.Rows()[1]["First name"], "matched loosely, in the file's order");
            Check.Equal("", reread.Rows()[0]["Country"], "the original row blank in the new column");

            var typed = reread.Rows<Person>();
            Check.Equal(2, typed[1].Id, "text converted into the property's type");

            await Assert.That(reread).ToHaveRowCountAsync(2);
            await Assert.That(reread).ToHaveColumnsAsync("first_name");
            await Assert.That(reread).ToContainRowsAsync(Table(["id", "FirstName"], ["1", "Ada"], ["2", "Grace"]));
            await Assert.That(reread).Not.ToContainRowAsync(new { FirstName = "Linus" });

            var failure = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(reread).ToContainRowAsync(new { FirstName = "Linus" }),
                "no Linus");
            Check.Contains("export.csv", failure.Message, "the file is named");
            Check.Contains("Grace", failure.Message, "and its rows shown");
        }
    }

    // ---------------------------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------------------------

    [Test("A document answers paths in the shape Precept.Api uses, exactly and then case-insensitively")]
    public void JsonPaths()
    {
        using var _ = EnterTest().Scope;
        var order = Json.Parse("""
            { "id": 42, "Status": "accepted", "customer": { "name": "Acme" },
              "lines": [ { "sku": "A1", "quantity": 2 }, { "sku": "B2", "quantity": 1.5 } ], "note": null }
            """);

        Check.Equal("42", order.Value("id"), "a number as its text");
        Check.Equal("accepted", order.Value("status"), "a property matched by any case when no exact one exists");
        Check.Equal("Acme", order.Value("$.customer.name"), "a leading $. is allowed");
        Check.Equal("B2", order.Value("lines[1].sku"), "brackets index an array");
        Check.Equal("1.5", order.Value("lines.1.quantity"), "and so does a dotted number");
        Check.Equal("A1, B2", string.Join(", ", order.Values("lines").Select(line => Json.Parse(line).Value("sku"))), "Values of an array are its elements' JSON");
        Check.Equal(2, order.Count("lines"), "an array's length");
        Check.Equal(1, order.Count("customer"), "an object's property count");
        Check.Equal(0, order.Count("missing"), "nothing counts as none");
        Check.Equal(null, order.Value("note"), "a JSON null reads as null");
        Check.True(order.Exists("note"), "but it exists");
        Check.False(order.Exists("lines.2"), "past the end does not");
        Check.Equal(2, order.Get<int>("lines.0.quantity"), "a part deserialised");
        Check.Equal("Acme", order.At("customer").Value("name"), "a part as a document of its own");

        var invalid = Check.Throws<ArgumentException>(() => Json.Parse("{ nope"), "not JSON");
        Check.Contains("not valid JSON", invalid.Message, "said plainly");
    }

    [Test("A document is built from a table, with the cells typed, and changed in place")]
    public async Task JsonBuildAndEdit()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            var order = Json.New()
                .Set("customer.id", 42)
                .Set("customer.reference", "007")
                .Set("lines", Json.Array(Table(["sku", "quantity", "gift"], ["A1", "2", "true"], ["B2", "1.5", "false"])))
                .Set("tags.0", "rush")
                .Add("tags", "fragile")
                .Add("customer", new { Country = "NL" })
                .Remove("lines.0.gift");

            var text = order.ToText(indent: false);
            Check.Contains("\"id\":42", text, "a number set stays a number");
            Check.Contains("\"reference\":\"007\"", text, "a string set stays a string, whatever it spells");
            Check.Contains("\"quantity\":2}", text, "a table cell is inferred into a number");
            Check.Contains("\"quantity\":1.5,\"gift\":false", text, "a decimal and a boolean too");
            Check.Contains("\"tags\":[\"rush\",\"fragile\"]", text, "an array created by index, then appended to");
            Check.Contains("\"country\":\"NL\"", text, "an object merged in, camelCase like the API module sends it");
            Check.False(order.Exists("lines.0.gift"), "the property removed");
            Check.True(order.Exists("lines.1.gift"), "from that element only");

            var path = await order.SaveAsync("order.json");
            Check.True(context.Artifacts.Any(artifact => artifact.Path == path), "attached");
            Check.Equal("42", Json.Load("order.json").Value("customer.id"), "loaded back by its bare name");

            var past = Check.Throws<InvalidOperationException>(() => order.Set("tags.5", "x"), "past the end");
            Check.Contains("past the end", past.Message, "the reason");

            var missing = Check.Throws<InvalidOperationException>(() => order.Remove("nothing.here"), "removing nothing");
            Check.Contains("nothing at", missing.Message, "is a mistake, not a no-op");
        }
    }

    [Test("Objects, dictionaries and rows become the document they describe")]
    public void JsonFromValues()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            Check.Equal("{\"registration\":\"AB12 CDE\",\"seats\":5,\"price\":0,\"registered\":\"2024-06-01\",\"kind\":1,\"notes\":null}",
                Json.From(new Vehicle { Registration = "AB12 CDE", Seats = 5, Registered = new DateOnly(2024, 6, 1), Kind = VehicleKind.Van }).ToText(indent: false),
                "an object serialised with the web defaults, exactly as Precept.Api sends one — an enum included");

            Check.Equal("[{\"Id\":1,\"Name\":\"Ada\"}]",
                Json.From(Table(["Id", "Name"], ["1", "Ada"])).ToText(indent: false),
                "rows as an array of objects, column names as they are, cells inferred");

            var rows = Json.Parse("[{\"id\":1,\"name\":\"Ada\",\"tags\":[\"x\"]},{\"id\":2}]").Rows();
            Check.Equal(2, rows.Count, "an array of objects reads as rows");
            Check.Equal(1m, rows[0]["id"], "a number as a decimal");
            Check.Equal("[\"x\"]", rows[0]["tags"], "and a nested value as its JSON");
        }
    }

    [Test("JSON assertions read through paths, compare documents by meaning and treat an array as a table")]
    public async Task JsonAssertions()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            var confirmation = Json.Parse("""
                { "status": "accepted", "order": 42, "lines": [ { "sku": "A1", "quantity": 2 }, { "sku": "B2", "quantity": 1 } ], "note": null }
                """);

            await Assert.That(confirmation).ToHaveNodeAsync("note");
            await Assert.That(confirmation).Not.ToHaveNodeAsync("error");
            await Assert.That(confirmation).ToHaveCountAsync("lines", 2);
            await Assert.That(confirmation).ToHaveValueAsync("order", "42");
            await Assert.That(confirmation).ToHaveValueAsync("Status", "accepted");
            await Assert.That(confirmation).ToBeEquivalentToAsync("""
                { "lines": [ { "quantity": 2, "sku": "A1" }, { "quantity": 1, "sku": "B2" } ], "note": null, "order": 42, "status": "accepted" }
                """);
            await Assert.That(confirmation.At("lines")).ToHaveRowCountAsync(2);
            await Assert.That(confirmation.At("lines")).ToHaveColumnsAsync("sku", "quantity");
            await Assert.That(confirmation.At("lines")).ToContainRowsAsync(Table(["SKU", "Quantity"], ["A1", "2.0"], ["B2", "1"]));
            await Assert.That(confirmation.At("lines")).Not.ToContainRowAsync(new { Sku = "C3" });

            var different = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(confirmation).ToBeEquivalentToAsync("{ \"status\": \"rejected\" }"),
                "not the same document");
            Check.Contains("Expected:", different.Message, "both are shown");
            Check.Contains("rejected", different.Message, "the expected");
            Check.Contains("accepted", different.Message, "and the actual");

            var wrong = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(confirmation).ToHaveValueAsync("status", "rejected"),
                "accepted is not rejected");
            Check.Contains("\"accepted\"", wrong.Message, "what was there");

            var nowhere = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(confirmation).ToHaveValueAsync("lines.5.sku", "A1"),
                "no sixth line");
            Check.Contains("nothing there", nowhere.Message, "the path led nowhere, which is a different failure from a wrong value");

            var missing = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Assert.That(confirmation.At("lines")).ToContainRowAsync(new { Sku = "C3" }),
                "no C3");
            Check.Contains("JSON array", missing.Message, "the table is named");
            Check.Contains("B2", missing.Message, "and its rows shown");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Reqnroll's <c>DataTableRow</c> is an <c>IDictionary&lt;string, string&gt;</c>, and
    /// <c>table.Rows</c> enumerates them. This is that shape without the package: what the module
    /// sees when a step hands it a table.
    /// </summary>
    private sealed class TableRow : Dictionary<string, string>;

    private static List<TableRow> Table(string[] header, params string[][] rows) =>
        [.. rows.Select(cells =>
        {
            var row = new TableRow();
            for (var i = 0; i < header.Length; i++)
            {
                row[header[i]] = cells[i];
            }

            return row;
        })];

    private static (PreceptTestContext Context, IDisposable Scope) EnterTest(Action<PreceptFilesSettings>? configure = null)
    {
        var artifacts = Path.Combine(Path.GetTempPath(), "precept-files-tests", Guid.NewGuid().ToString("N"));

        var services = new ServiceCollection();
        services.AddSingleton(new PreceptRunPaths(artifacts));
        services.AddPreceptFiles(configure);

        var context = new PreceptTestContext(
            "files-1",
            "a files test",
            "Precept.Tests.FilesTests",
            "Files",
            [],
            services.BuildServiceProvider(),
            CancellationToken.None);

        return (context, new TestScope(context, artifacts));
    }

    /// <summary>
    /// Runs <paramref name="work"/> with no ambient test: the context is an AsyncLocal, and a task
    /// started with flow suppressed does not inherit it.
    /// </summary>
    private static Task<T> OutsideAnyTestAsync<T>(Func<Task<T>> work)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(work);
        }
    }

    /// <summary>Leaves the ambient context, disposes what the test opened, and removes its files.</summary>
    private sealed class TestScope(PreceptTestContext context, string artifacts) : IDisposable
    {
        private readonly IDisposable _ambient = PreceptTestContext.Enter(context);

        public void Dispose()
        {
            _ambient.Dispose();
            context.DisposeResourcesAsync().GetAwaiter().GetResult();

            try
            {
                Directory.Delete(artifacts, recursive: true);
            }
            catch (IOException)
            {
                // A file still open is the OS's business; a leftover temp directory is not a failure.
            }
        }
    }

    private sealed class Person
    {
        public int Id { get; set; }

        public string FirstName { get; set; } = string.Empty;
    }

    private enum VehicleKind
    {
        Car,
        Van,
    }

    private sealed class Vehicle
    {
        public string Registration { get; set; } = string.Empty;

        public int Seats { get; set; }

        public decimal Price { get; set; }

        public DateOnly Registered { get; set; }

        public VehicleKind Kind { get; set; }

        public string? Notes { get; set; }
    }
}
