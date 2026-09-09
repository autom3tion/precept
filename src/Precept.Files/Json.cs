using System.Text.Json;
using System.Text.Json.Nodes;

namespace Precept.Files;

/// <summary>
/// JSON for tests: a document built for the system under test to consume, one it produced read
/// back and queried by path, and one it already has changed in place.
/// </summary>
/// <remarks>
/// <para>
/// Paths are the ones <c>Precept.Api</c> uses for <c>ToHaveJsonValueAsync</c>: property names
/// joined by dots, an array element by its index — <c>data.items.0.name</c>, or
/// <c>data.items[0].name</c>, with or without a leading <c>$.</c>. A property is matched exactly
/// first and case-insensitively second, so a step can say <c>Status</c> for a <c>status</c>.
/// </para>
/// <para>
/// A row's cells — a data table's, a query's — are inferred into numbers, booleans and dates when
/// <c>Files:InferCellTypes</c> is on, because a table can only hand them over as text. A value set
/// directly is written as the type it has: <c>Set("id", "42")</c> writes a string and
/// <c>Set("id", 42)</c> a number. An object is serialised with the web defaults —
/// <c>camelCase</c> property names — the same way <c>Precept.Api</c> sends one.
/// </para>
/// <para>
/// The document is a <see cref="JsonNode"/> underneath and is handed out as one.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [When("an order is placed with")]
/// public async Task PlaceOrder(DataTable table)
/// {
///     var order = Json.New()
///         .Set("customer.id", 42)
///         .Set("lines", Json.Array(table.Rows));    // [{ "sku": "A1", "quantity": 2 }, …]
///
///     await Rest.Post("/orders").WithBody(order.ToText(), "application/json").SendAsync();
/// }
///
/// [Then("the order file lists")]
/// public async Task OrderFileLists(DataTable table)
/// {
///     var order = Json.Load("order.json");
///     await Assert.That(order.At("lines")).ToContainRowsAsync(table.Rows);
/// }
/// </code>
/// </example>
public static class Json
{
    /// <summary>The serializer options objects are written and read with: the web defaults, case-insensitive on the way in.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Parses JSON text.</summary>
    /// <exception cref="ArgumentException">The text is not JSON.</exception>
    public static JsonFile Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        FileLocations.EnsureRegistered();

        try
        {
            return new JsonFile(JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }), path: null);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The text is not valid JSON: {ex.Message}", nameof(json), ex);
        }
    }

    /// <summary>
    /// Loads a JSON file. A relative <paramref name="path"/> is looked for in the running test's
    /// artifact directory, then beside the test binary, then in the current directory.
    /// </summary>
    /// <exception cref="FileNotFoundException">None of those places has it.</exception>
    public static JsonFile Load(string path)
    {
        FileLocations.EnsureRegistered();
        var resolved = FileLocations.ForReading(path);
        var file = Parse(File.ReadAllText(resolved));
        file.Path = resolved;
        return file;
    }

    /// <summary>Loads JSON from a stream — a download, an API response body.</summary>
    public static JsonFile Load(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        FileLocations.EnsureRegistered();

        using var reader = new StreamReader(content, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>A new document whose root is an empty object.</summary>
    public static JsonFile New() => new(new JsonObject(), path: null);

    /// <summary>
    /// A document from a value: an object or a dictionary becomes the root object, a sequence of
    /// rows — <c>table.Rows</c>, a query result — the root array, a <see cref="JsonNode"/> is
    /// used as it is.
    /// </summary>
    public static JsonFile From(object? value) => new(JsonValues.ToNode(value), path: null);

    /// <summary>
    /// One object per row — the shape a data table takes in JSON. Cells are inferred into numbers,
    /// booleans and dates when <c>Files:InferCellTypes</c> is on; column names are used as they are.
    /// </summary>
    public static JsonArray Array<T>(IEnumerable<T> rows)
    {
        var infer = FileLocations.Settings().InferCellTypes;
        return new JsonArray([.. RowSource.From(rows).Select(row => JsonValues.FromRow(row, infer))]);
    }
}
