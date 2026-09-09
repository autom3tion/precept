using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Precept.Files;

/// <summary>
/// A JSON document — parsed, loaded or built — read and changed through paths.
/// </summary>
/// <remarks>
/// <see cref="Root"/> is the <see cref="JsonNode"/> underneath, for anything this type does not
/// name. <see cref="At"/> narrows to a part of the document, sharing the same tree, which is how a
/// nested array is asserted on as a table.
/// </remarks>
public sealed class JsonFile : ITable
{
    private readonly JsonNode? _root;

    internal JsonFile(JsonNode? root, string? path)
    {
        FileLocations.EnsureRegistered();

        _root = root;
        Path = path;
    }

    /// <summary>The root node, for LINQ over the tree or anything this type does not offer.</summary>
    /// <exception cref="InvalidOperationException">The document is the JSON literal <c>null</c>.</exception>
    public JsonNode Root => _root ?? throw new InvalidOperationException("The document is a JSON null, which has nothing to read.");

    /// <summary>Where the document was loaded from or last saved to, or <see langword="null"/> for one never on disk.</summary>
    public string? Path { get; internal set; }

    /// <summary>
    /// The part of the document at <paramref name="path"/>, as a document of its own over the same
    /// tree: a change through it is a change to this one.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is nothing at the path.</exception>
    public JsonFile At(string path)
    {
        var node = Find(path, out var found);

        if (!found)
        {
            throw new InvalidOperationException($"There is nothing at '{path}' in {this}.");
        }

        return new JsonFile(node, path: null);
    }

    /// <summary>
    /// The text of what is at <paramref name="path"/>: a string as itself, a number or boolean as
    /// it is written, an object or array as its JSON. <see langword="null"/> when the path leads
    /// nowhere or to a JSON null.
    /// </summary>
    public string? Value(string path) => Find(path, out var found) is { } node && found ? JsonValues.Text(node) : null;

    /// <summary>
    /// The texts of the elements of the array at <paramref name="path"/>, or the one value there,
    /// or nothing.
    /// </summary>
    public IReadOnlyList<string> Values(string path) => Find(path, out var found) switch
    {
        JsonArray array when found => [.. array.Select(element => element is null ? "null" : JsonValues.Text(element))],
        { } node when found => [JsonValues.Text(node)],
        _ => [],
    };

    /// <summary>The node at <paramref name="path"/>, or <see langword="null"/>.</summary>
    public JsonNode? Node(string path) => Find(path, out _);

    /// <summary>
    /// How many things are at <paramref name="path"/>: an array's elements, an object's properties,
    /// one for a value, none for nothing.
    /// </summary>
    public int Count(string path) => Find(path, out var found) switch
    {
        _ when !found => 0,
        JsonArray array => array.Count,
        JsonObject obj => obj.Count,
        _ => 1,
    };

    /// <summary>Whether there is anything at <paramref name="path"/>, a JSON null included.</summary>
    public bool Exists(string path)
    {
        Find(path, out var found);
        return found;
    }

    /// <summary>The whole document as a <typeparamref name="T"/>, with <see cref="Json.Options"/> unless others are given.</summary>
    public T As<T>(JsonSerializerOptions? options = null) =>
        Root.Deserialize<T>(options ?? Json.Options)
        ?? throw new InvalidOperationException($"{this} deserialised to null rather than a {typeof(T).Name}.");

    /// <summary>The part at <paramref name="path"/> as a <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">There is nothing at the path.</exception>
    public T Get<T>(string path, JsonSerializerOptions? options = null) => At(path).As<T>(options);

    /// <summary>
    /// Sets the value at <paramref name="path"/>, creating the objects on the way to it — an
    /// array along the way when the next segment is an index — and replacing what is there. An
    /// array index may be at most one past the end, which appends.
    /// </summary>
    /// <param name="path">Where to write.</param>
    /// <param name="value">
    /// A scalar, a dictionary or object — serialised — a sequence of rows, or a <see cref="JsonNode"/>.
    /// </param>
    public JsonFile Set(string path, object? value)
    {
        var segments = JsonValues.Segments(path);

        if (segments.Length == 0)
        {
            throw new ArgumentException("Set needs a path to a property or an element; the root is replaced by building a new document.", nameof(path));
        }

        var parent = Root;

        for (var i = 0; i < segments.Length - 1; i++)
        {
            var next = JsonValues.Child(parent, segments[i]);

            if (next is null)
            {
                next = int.TryParse(segments[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out _) ? new JsonArray() : new JsonObject();
                JsonValues.Write(parent, segments[i], next, path);
            }

            parent = next;
        }

        JsonValues.Write(parent, segments[^1], JsonValues.ToNode(value), path);
        return this;
    }

    /// <summary>
    /// Adds to what is at <paramref name="path"/>: an element to an array — created if the path
    /// leads nowhere — or, when an object is there and <paramref name="value"/> is an object or a
    /// dictionary, its properties, replacing any of the same name.
    /// </summary>
    public JsonFile Add(string path, object? value)
    {
        var target = Find(path, out var found);

        if (!found)
        {
            Set(path, new JsonArray());
            target = Find(path, out _);
        }

        switch (target)
        {
            case JsonArray array:
                array.Add(JsonValues.ToNode(value));
                break;
            case JsonObject obj when JsonValues.ToNode(value) is JsonObject properties:
                foreach (var property in properties.ToArray())
                {
                    properties.Remove(property.Key);
                    obj[property.Key] = property.Value;
                }

                break;
            case JsonObject:
                throw new InvalidOperationException($"'{path}' is an object; Add takes an object or a dictionary to merge into it, or Set a property by its path.");
            default:
                throw new InvalidOperationException($"'{path}' is a value, which nothing can be added to.");
        }

        return this;
    }

    /// <summary>Removes the property or element at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidOperationException">There is nothing at the path — a silent no-op here would be a test that checks nothing.</exception>
    public JsonFile Remove(string path)
    {
        var segments = JsonValues.Segments(path);

        if (segments.Length == 0 || !Exists(path))
        {
            throw new InvalidOperationException($"There is nothing at '{path}' in {this} to remove.");
        }

        var parent = segments.Length == 1 ? Root : Find(string.Join('.', segments[..^1]), out _)!;

        switch (parent)
        {
            case JsonArray array:
                array.RemoveAt(int.Parse(segments[^1], CultureInfo.InvariantCulture));
                break;
            case JsonObject obj:
                obj.Remove(JsonValues.PropertyName(obj, segments[^1]) ?? segments[^1]);
                break;
        }

        return this;
    }

    /// <summary>
    /// The array at <paramref name="path"/> — or the root, with none — as rows, one per object
    /// element, for a comparison against a data table or a sheet written from it.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows(string? path = null)
    {
        var node = path is null ? _root : Find(path, out _);

        return node is JsonArray array
            ? [.. array.OfType<JsonObject>().Select(JsonValues.ToRow)]
            : [];
    }

    /// <summary>The document as text, indented unless asked otherwise.</summary>
    public string ToText(bool indent = true) =>
        _root is null ? "null" : _root.ToJsonString(new JsonSerializerOptions(Json.Options) { WriteIndented = indent });

    /// <summary>
    /// Saves the document and returns the path. A relative <paramref name="fileName"/> lands in the
    /// running test's artifact directory, where the file is attached to the test's result; with no
    /// name, the document is saved back where it was loaded from.
    /// </summary>
    /// <param name="fileName">Where to write, or <see langword="null"/> for <see cref="Path"/>.</param>
    /// <param name="description">How the attachment is labelled in reports. Defaults to the file name.</param>
    /// <exception cref="InvalidOperationException">No name was given and the document has never been on disk.</exception>
    public async Task<string> SaveAsync(string? fileName = null, string? description = null)
    {
        var target = fileName is null
            ? Path ?? throw new InvalidOperationException(
                "This document was not loaded from a file, so SaveAsync needs a file name to write it to.")
            : FileLocations.ForWriting(fileName);

        var token = PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
        await File.WriteAllTextAsync(target, ToText(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), token).ConfigureAwait(false);
        Path = target;

        FileLocations.Written(target, description ?? System.IO.Path.GetFileName(target));
        return target;
    }

    /// <inheritdoc />
    public override string ToString() => Path ?? _root switch
    {
        JsonArray array => $"JSON array of {array.Count}",
        JsonObject => "JSON object",
        null => "JSON null",
        _ => "JSON value",
    };

    string ITable.Description => Path is null ? "The JSON array" : $"'{System.IO.Path.GetFileName(Path)}'";

    /// <summary>The union of the objects' property names, in the order first seen — empty when the root is not an array.</summary>
    public IReadOnlyList<string> Columns =>
        [.. Rows().SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal)];

    /// <summary>The root array's length, or 0 when the root is not an array.</summary>
    public int RowCount => _root is JsonArray array ? array.Count : 0;

    IReadOnlyList<IReadOnlyDictionary<string, object?>> ITable.Rows() => Rows();

    private JsonNode? Find(string path, out bool found)
    {
        var current = _root;
        found = true;

        foreach (var segment in JsonValues.Segments(path))
        {
            if (current is null || !JsonValues.Has(current, segment))
            {
                found = false;
                return null;
            }

            current = JsonValues.Child(current, segment);
        }

        return current;
    }
}

/// <summary>Paths, and the conversions between CLR values, rows and nodes.</summary>
internal static class JsonValues
{
    /// <summary><c>$.data.items[0].name</c> → <c>data</c>, <c>items</c>, <c>0</c>, <c>name</c>.</summary>
    public static string[] Segments(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var trimmed = path.Trim();

        if (trimmed == "$" || trimmed.Length == 0)
        {
            return [];
        }

        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        return [.. trimmed
            .Replace("[", ".", StringComparison.Ordinal)
            .Replace("]", string.Empty, StringComparison.Ordinal)
            .Split('.', StringSplitOptions.RemoveEmptyEntries)];
    }

    public static bool Has(JsonNode parent, string segment) => parent switch
    {
        JsonObject obj => PropertyName(obj, segment) is not null,
        JsonArray array => int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Count,
        _ => false,
    };

    public static JsonNode? Child(JsonNode parent, string segment) => parent switch
    {
        JsonObject obj => PropertyName(obj, segment) is { } name ? obj[name] : null,
        JsonArray array => int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Count ? array[index] : null,
        _ => null,
    };

    /// <summary>The property's name as the object spells it: an exact match first, then any case.</summary>
    public static string? PropertyName(JsonObject obj, string name)
    {
        if (obj.ContainsKey(name))
        {
            return name;
        }

        return obj.Select(property => property.Key)
            .FirstOrDefault(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
    }

    public static void Write(JsonNode parent, string segment, JsonNode? value, string path)
    {
        switch (parent)
        {
            case JsonObject obj:
                obj[PropertyName(obj, segment) ?? segment] = value;
                break;
            case JsonArray array when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index <= array.Count:
                if (index == array.Count)
                {
                    array.Add(value);
                }
                else
                {
                    array[index] = value;
                }

                break;
            case JsonArray array:
                throw new InvalidOperationException(
                    $"'{path}' indexes past the end of an array of {array.Count}; an index may be at most the length, which appends.");
            default:
                throw new InvalidOperationException($"'{path}' goes through a value, which has no properties or elements.");
        }
    }

    /// <summary>
    /// A node for a CLR value: a scalar as itself, a dictionary-shaped value as an object with its
    /// cells inferred, a sequence as an array, anything else serialised. A node that already has a
    /// parent is copied, since a node can have one.
    /// </summary>
    public static JsonNode? ToNode(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return node.Parent is null ? node : node.DeepClone();
            case JsonElement element:
                return JsonValue.Create(element);
        }

        if (RowSource.IsScalar(value.GetType()))
        {
            return Scalar(value);
        }

        if (IsDictionaryShaped(value) || value is System.Collections.IDictionary)
        {
            return FromRow(RowSource.FromObject(value), FileLocations.Settings().InferCellTypes);
        }

        if (value is System.Collections.IEnumerable sequence)
        {
            return new JsonArray([.. sequence.Cast<object?>().Select(ToNode)]);
        }

        return JsonSerializer.SerializeToNode(value, value.GetType(), Json.Options);
    }

    /// <summary>
    /// An object with a property per cell. A row's cells are text by necessity — a data table has
    /// no other kind — so they are the one place text is inferred into a number, a boolean or a
    /// date; a value set directly is written as the type it has.
    /// </summary>
    public static JsonObject FromRow(Row row, bool inferCells)
    {
        var obj = new JsonObject();

        foreach (var (key, cell) in row.Cells)
        {
            obj[key] = cell is string text && inferCells ? Scalar(RowSource.Infer(text)) : ToNode(cell);
        }

        return obj;
    }

    /// <summary>A row from an object: a value as itself, a nested object or array as its JSON text.</summary>
    public static IReadOnlyDictionary<string, object?> ToRow(JsonObject obj)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        foreach (var property in obj)
        {
            row[property.Key] = property.Value switch
            {
                null => null,
                JsonValue scalar => Clr(scalar),
                var nested => nested.ToJsonString(),
            };
        }

        return row;
    }

    /// <summary>The text of a node the way a data table would compare it.</summary>
    public static string Text(JsonNode node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value => RowSource.Text(Clr(value)),
        _ => node.ToJsonString(),
    };

    private static object? Clr(JsonValue value)
    {
        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        if (value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        if (value.TryGetValue<decimal>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<double>(out var real))
        {
            return real;
        }

        return value.ToJsonString();
    }

    private static JsonNode? Scalar(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        short number => JsonValue.Create(number),
        byte number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        float number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        DateTime date => JsonValue.Create(date),
        DateTimeOffset date => JsonValue.Create(date),
        DateOnly date => JsonValue.Create(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        TimeOnly time => JsonValue.Create(time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
        Guid guid => JsonValue.Create(guid),
        Enum member => JsonValue.Create(member.ToString()),
        _ => JsonValue.Create(RowSource.Text(value)),
    };

    private static bool IsDictionaryShaped(object value) =>
        value.GetType().GetInterfaces().Any(i =>
            i.IsGenericType
            && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            && i.GetGenericArguments()[0] is { IsGenericType: true } element
            && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
            && element.GetGenericArguments()[0] == typeof(string));
}
