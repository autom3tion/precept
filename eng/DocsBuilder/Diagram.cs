namespace Precept.DocsBuilder;

/// <summary>
/// Draws a <c>mermaid</c> block as an inline SVG while the site is generated, so a page needs no
/// diagram library and the drawing follows the theme through the stylesheet.
/// </summary>
/// <remarks>
/// Reads only the part of Mermaid the pages use: a top-down flowchart of boxes, stores and arrows.
/// Anything else throws, because a line that is skipped leaves a diagram that looks finished and
/// is wrong.
/// </remarks>
internal static partial class Diagram
{
    private const double TitleSize = 14;
    private const double DetailSize = 12.5;
    private const double LineHeight = 19;
    private const double RankGap = 30;
    private const double NodeGap = 28;
    private const double Margin = 6;
    private const double StoreCap = 7;

    private enum Kind { Box, Store, Label, Bend }

    private sealed record TextLine(string Text, bool Bold);

    private sealed class Node(Kind kind, IReadOnlyList<TextLine> lines)
    {
        public Kind Kind { get; } = kind;
        public IReadOnlyList<TextLine> Lines { get; } = lines;
        public List<Node> From { get; } = [];
        public List<Node> To { get; } = [];
        public int Rank { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; init; }
        public double Height { get; set; }
        public double Top => Y - (Height / 2);
        public double Bottom => Y + (Height / 2);
        public bool IsShape => Kind is Kind.Box or Kind.Store;
    }

    private sealed record Edge(string From, string To, string? Label);

    /// <exception cref="FormatException">The source uses something this cannot draw.</exception>
    public static string Render(string source)
    {
        var (title, nodes, edges) = Parse(source);
        var ranks = Rank(nodes, edges);
        Order(ranks);
        Place(ranks);
        return Draw(title, ranks);
    }

    private static (string Title, Dictionary<string, Node> Nodes, List<Edge> Edges) Parse(string source)
    {
        var lines = source.ReplaceLineEndings("\n").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        if (lines.FirstOrDefault() != "flowchart TD")
        {
            throw new FormatException("a diagram has to start with 'flowchart TD'");
        }

        string? title = null;
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var edges = new List<Edge>();

        foreach (var line in lines.Skip(1))
        {
            if (TitleLine().Match(line) is { Success: true } named)
            {
                title = named.Groups["title"].Value;
            }
            else if (NodeLine().Match(line) is { Success: true } node)
            {
                var kind = node.Groups["store"].Success ? Kind.Store : Kind.Box;
                var text = node.Groups[kind is Kind.Store ? "store" : "box"].Value;
                if (!nodes.TryAdd(node.Groups["id"].Value, Shape(kind, text)))
                {
                    throw new FormatException($"the diagram declares '{node.Groups["id"].Value}' twice");
                }
            }
            else if (EdgeLine().IsMatch(line))
            {
                var ids = Arrow().Split(line);
                var arrows = Arrow().Matches(line);
                for (var i = 0; i < arrows.Count; i++)
                {
                    var label = arrows[i].Value.Split('"') is [_, var text, _] ? WebUtility.HtmlDecode(text) : null;
                    edges.Add(new Edge(ids[i], ids[i + 1], label));
                }
            }
            else
            {
                throw new FormatException($"the diagram has a line that cannot be drawn: {line}");
            }
        }

        if (edges.SelectMany(e => new[] { e.From, e.To }).FirstOrDefault(id => !nodes.ContainsKey(id)) is { } missing)
        {
            throw new FormatException($"the diagram has an arrow to '{missing}', which it does not declare");
        }

        if (nodes.Count == 0 || title is null)
        {
            throw new FormatException(
                "a diagram needs boxes, and an 'accTitle:' line that says what it shows to somebody who cannot see it");
        }

        return (title, nodes, edges);
    }

    private static Node Shape(Kind kind, string label)
    {
        var lines = label.Split("<br/>").Select(line =>
        {
            var bold = BoldLine().Match(line);
            var text = bold.Success ? bold.Groups["text"].Value : line;
            return text.Contains('<', StringComparison.Ordinal)
                ? throw new FormatException($"a diagram's text can hold only whole <b> lines and <br/>: {label}")
                : new TextLine(WebUtility.HtmlDecode(text), bold.Success);
        }).ToList();

        return new Node(kind, lines)
        {
            Width = Math.Max(110, lines.Max(Measure) + 36),
            Height = (lines.Count * LineHeight) + 22 + (kind is Kind.Store ? 2 * StoreCap : 0),
        };
    }

    /// <summary>
    /// An estimate, on the wide side: which of the stylesheet's fonts a reader has is not known
    /// here, and text that leaves its box is worse than a box with some room.
    /// </summary>
    private static double Measure(TextLine line) =>
        line.Text.Sum(c => c switch
        {
            'i' or 'j' or 'l' or 'I' or '.' or ',' or '\'' or '|' or ':' => 0.30,
            'f' or 't' or 'r' or ' ' or '(' or ')' or '[' or ']' or '-' or '/' => 0.40,
            'm' or 'w' or 'M' or 'W' or '@' => 0.92,
            _ => char.IsUpper(c) ? 0.70 : 0.58,
        }) * (line.Bold ? TitleSize * 1.04 : DetailSize);

    /// <summary>
    /// Puts every node below everything that points at it. An arrow that crosses a rank gets a node
    /// there, and so does its label, so the ordering keeps room for both and neither ends up on top
    /// of a box.
    /// </summary>
    private static List<List<Node>> Rank(Dictionary<string, Node> nodes, List<Edge> edges)
    {
        for (var pass = 0; ; pass++)
        {
            var moved = false;
            foreach (var edge in edges)
            {
                var least = nodes[edge.From].Rank + (edge.Label is null ? 1 : 2);
                if (nodes[edge.To].Rank < least)
                {
                    nodes[edge.To].Rank = least;
                    moved = true;
                }
            }

            if (!moved)
            {
                break;
            }

            if (pass > nodes.Count)
            {
                throw new FormatException("the diagram's arrows form a circle, which cannot be drawn top to bottom");
            }
        }

        var ranks = Enumerable.Range(0, nodes.Values.Max(n => n.Rank) + 1).Select(_ => new List<Node>()).ToList();
        foreach (var node in nodes.Values)
        {
            ranks[node.Rank].Add(node);
        }

        foreach (var edge in edges)
        {
            var last = nodes[edge.From];
            var target = nodes[edge.To];
            for (var rank = last.Rank + 1; rank < target.Rank; rank++)
            {
                var text = new TextLine(edge.Label ?? string.Empty, Bold: false);
                var between = edge.Label is not null && rank == target.Rank - 1
                    ? new Node(Kind.Label, [text]) { Width = Measure(text) + 8, Height = LineHeight }
                    : new Node(Kind.Bend, []) { Width = 4 };
                between.Rank = rank;
                ranks[rank].Add(between);
                Connect(last, between);
                last = between;
            }

            Connect(last, target);
        }

        return ranks;

        static void Connect(Node from, Node to)
        {
            from.To.Add(to);
            to.From.Add(from);
        }
    }

    /// <summary>Sorts each rank by where its neighbours are, and keeps the order with the fewest crossings.</summary>
    private static void Order(List<List<Node>> ranks)
    {
        var best = ranks.Select(r => r.ToList()).ToList();
        var fewest = Crossings(ranks);

        for (var sweep = 0; sweep < 12 && fewest > 0; sweep++)
        {
            var down = sweep % 2 == 0;
            for (var step = 1; step < ranks.Count; step++)
            {
                var rank = down ? step : ranks.Count - 1 - step;
                var beside = ranks[down ? rank - 1 : rank + 1];
                ranks[rank] = [.. ranks[rank]
                    .Select((node, index) => (node, index))
                    .OrderBy(n =>
                    {
                        var neighbours = down ? n.node.From : n.node.To;
                        return neighbours.Count == 0 ? n.index : neighbours.Average(beside.IndexOf);
                    })
                    .Select(n => n.node)];
            }

            if (Crossings(ranks) is var crossings && crossings < fewest)
            {
                fewest = crossings;
                best = ranks.Select(r => r.ToList()).ToList();
            }
        }

        for (var i = 0; i < ranks.Count; i++)
        {
            ranks[i] = best[i];
        }
    }

    private static int Crossings(List<List<Node>> ranks)
    {
        var count = 0;
        for (var i = 0; i + 1 < ranks.Count; i++)
        {
            var next = ranks[i + 1];
            var arrows = ranks[i].SelectMany((node, from) => node.To.Select(to => (From: from, To: next.IndexOf(to)))).ToList();
            count += arrows.Sum(a => arrows.Count(b => a.From < b.From && a.To > b.To));
        }

        return count;
    }

    private static void Place(List<List<Node>> ranks)
    {
        var y = Margin;
        foreach (var rank in ranks)
        {
            var height = rank.Max(n => n.Height);
            foreach (var node in rank)
            {
                node.Y = y + (height / 2);

                // A bend runs the full height of its rank, so an arrow passes the boxes beside it
                // in a straight line instead of cutting across a corner.
                if (node.Kind is Kind.Bend)
                {
                    node.Height = height;
                }
            }

            y += height + RankGap;
            Settle(rank, _ => (0, 1));
        }

        // Every pass moves each rank a little closer to its neighbours, and this many is where the
        // drawing has stopped changing.
        for (var sweep = 0; sweep < 200; sweep++)
        {
            foreach (var rank in sweep % 2 == 0 ? ranks : Enumerable.Reverse(ranks))
            {
                Settle(rank, node =>
                {
                    var pulls = node.From.Concat(node.To).Select(n => (n.X, Weight: Pull(node, n))).ToList();
                    var weight = pulls.Sum(p => p.Weight);
                    return weight == 0 ? (node.X, 1) : (pulls.Sum(p => p.X * p.Weight) / weight, weight);
                });
            }
        }

        var left = ranks.SelectMany(r => r).Min(n => n.X - (n.Width / 2)) - Margin;
        foreach (var node in ranks.SelectMany(r => r))
        {
            node.X -= left;
        }
    }

    /// <summary>
    /// How much an arrow wants to be straight. The two halves of a long or labelled one want it most,
    /// and an arrow without a label more than one with, because a diagram's main line has none.
    /// </summary>
    private static double Pull(Node a, Node b) =>
        (a.IsShape, b.IsShape) switch
        {
            (true, true) => 4,
            (false, false) => 8,
            _ => 1,
        };

    /// <summary>
    /// Moves a rank's nodes as close as possible to where they want to be while keeping their order
    /// and the gap between them. Nodes that would overlap are merged into a block that moves as one.
    /// </summary>
    private static void Settle(List<Node> rank, Func<Node, (double X, double Weight)> wanted)
    {
        var blocks = new List<(double Sum, double Weight, int Count)>();
        var offsets = new double[rank.Count];

        for (var i = 0; i < rank.Count; i++)
        {
            offsets[i] = i == 0 ? 0 : offsets[i - 1] + ((rank[i - 1].Width + rank[i].Width) / 2) + NodeGap;
            var (x, weight) = wanted(rank[i]);
            blocks.Add(((x - offsets[i]) * weight, weight, 1));

            while (blocks.Count > 1 && blocks[^2].Sum / blocks[^2].Weight > blocks[^1].Sum / blocks[^1].Weight)
            {
                blocks[^2] = (blocks[^2].Sum + blocks[^1].Sum, blocks[^2].Weight + blocks[^1].Weight, blocks[^2].Count + blocks[^1].Count);
                blocks.RemoveAt(blocks.Count - 1);
            }
        }

        var index = 0;
        foreach (var (sum, weight, count) in blocks)
        {
            for (var end = index + count; index < end; index++)
            {
                rank[index].X = (sum / weight) + offsets[index];
            }
        }
    }

    private static string Draw(string title, List<List<Node>> ranks)
    {
        var nodes = ranks.SelectMany(r => r).ToList();
        var width = nodes.Max(n => n.X + (n.Width / 2)) + Margin;
        var height = nodes.Max(n => n.Bottom) + Margin;

        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg role=\"img\" aria-label=\"{WebUtility.HtmlEncode(title)}\" ")
            .Append(CultureInfo.InvariantCulture, $"width=\"{width:0}\" height=\"{height:0}\" viewBox=\"0 0 {width:0.#} {height:0.#}\">\n");

        foreach (var from in nodes)
        {
            foreach (var to in from.To)
            {
                DrawArrow(svg, from, to);
            }

            if (from.Kind is Kind.Bend)
            {
                svg.Append(CultureInfo.InvariantCulture, $"<path class=\"d-line\" d=\"M{from.X:0.#} {from.Top:0.#}V{from.Bottom:0.#}\"/>\n");
            }
        }

        foreach (var node in nodes.Where(n => n.Kind is not Kind.Bend))
        {
            DrawNode(svg, node);
        }

        return svg.Append("</svg>").ToString();
    }

    private static void DrawArrow(StringBuilder svg, Node from, Node to)
    {
        var x1 = Port(from, from.To, to);
        var x2 = Port(to, to.From, from);
        var y1 = from.Bottom;
        var y2 = to.IsShape ? to.Top - 7 : to.Top;
        var middle = (y1 + y2) / 2;

        svg.Append(CultureInfo.InvariantCulture, $"<path class=\"d-line\" d=\"M{x1:0.#} {y1:0.#}C{x1:0.#} {middle:0.#} {x2:0.#} {middle:0.#} {x2:0.#} {y2:0.#}\"/>\n");

        // Drawn rather than a <marker>, which needs an id that is unique on the page.
        if (to.IsShape)
        {
            svg.Append(CultureInfo.InvariantCulture, $"<path class=\"d-head\" d=\"M{x2 - 4.5:0.#} {y2 - 1:0.#}h9L{x2:0.#} {to.Top:0.#}z\"/>\n");
        }
    }

    /// <summary>Spreads the arrows on one side of a box, in the order of what they lead to.</summary>
    private static double Port(Node node, List<Node> neighbours, Node neighbour)
    {
        if (!node.IsShape || neighbours.Count == 1)
        {
            return node.X;
        }

        var index = neighbours.OrderBy(n => n.X).ToList().IndexOf(neighbour);
        var gap = Math.Min(26, node.Width * 0.6 / (neighbours.Count - 1));
        return node.X + ((index - ((neighbours.Count - 1) / 2.0)) * gap);
    }

    private static void DrawNode(StringBuilder svg, Node node)
    {
        var left = node.X - (node.Width / 2);

        if (node.Kind is Kind.Box)
        {
            svg.Append(CultureInfo.InvariantCulture, $"<rect class=\"d-box\" x=\"{left:0.#}\" y=\"{node.Top:0.#}\" width=\"{node.Width:0.#}\" height=\"{node.Height:0.#}\" rx=\"8\"/>\n");
        }
        else if (node.Kind is Kind.Store)
        {
            var arc = string.Create(CultureInfo.InvariantCulture, $"a{node.Width / 2:0.##} {StoreCap} 0 0 ");
            var top = node.Top + StoreCap;
            var side = node.Height - (2 * StoreCap);
            svg.Append(CultureInfo.InvariantCulture, $"<path class=\"d-box d-store\" d=\"M{left:0.#} {top:0.#}{arc}1 {node.Width:0.##} 0v{side:0.#}{arc}1 {-node.Width:0.##} 0z\"/>\n")
                .Append(CultureInfo.InvariantCulture, $"<path class=\"d-rim\" d=\"M{left:0.#} {top:0.#}{arc}0 {node.Width:0.##} 0\"/>\n");
        }

        // The rim of a store takes room at the top, so its text sits a little lower.
        var middle = node.Y + (node.Kind is Kind.Store ? StoreCap / 2 : 0);
        for (var i = 0; i < node.Lines.Count; i++)
        {
            var y = middle + ((i - ((node.Lines.Count - 1) / 2.0)) * LineHeight) + 4.5;
            var style = node.Kind is Kind.Label ? "d-label" : node.Lines[i].Bold ? "d-title" : "d-detail";
            svg.Append(CultureInfo.InvariantCulture, $"<text class=\"{style}\" x=\"{node.X:0.#}\" y=\"{y:0.#}\">")
                .Append(WebUtility.HtmlEncode(node.Lines[i].Text)).Append("</text>\n");
        }
    }

    [GeneratedRegex(@"^accTitle:\s*(?<title>.+)$")]
    private static partial Regex TitleLine();

    [GeneratedRegex("""^(?<id>\w+)(?:\[\("(?<store>[^"]+)"\)\]|\["(?<box>[^"]+)"\])$""")]
    private static partial Regex NodeLine();

    [GeneratedRegex("""^\w+(?:\s*-->(?:\|"[^"]+"\|)?\s*\w+)+$""")]
    private static partial Regex EdgeLine();

    [GeneratedRegex("""\s*-->(?:\|"[^"]+"\|)?\s*""")]
    private static partial Regex Arrow();

    [GeneratedRegex("^<b>(?<text>[^<]*)</b>$")]
    private static partial Regex BoldLine();
}
