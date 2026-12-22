var root = Argument("--root") ?? RepositoryRoot();
var input = Argument("--input") ?? Path.Combine(root, "docs", "site");
var output = Argument("--output") ?? Path.Combine(root, "artifacts", "site");
var theme = Argument("--theme") ?? Path.Combine(AppContext.BaseDirectory, "theme");

if (Directory.Exists(output))
{
    Directory.Delete(output, recursive: true);
}

var builder = new SiteBuilder(root, input, output, theme);
var problems = builder.Build();
Console.WriteLine($"[docs] {builder.PageCount} pages → {output}");

foreach (var problem in builder.Problems)
{
    Console.Error.WriteLine($"[docs] {problem}");
}

if (problems > 0)
{
    Console.Error.WriteLine($"[docs] {problems} problem(s). The site was written, but do not publish it.");
}

return problems == 0 ? 0 : 1;

string? Argument(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static string RepositoryRoot()
{
    var directory = new DirectoryInfo(Directory.GetCurrentDirectory());

    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Precept.slnx")))
    {
        directory = directory.Parent;
    }

    return directory?.FullName
        ?? throw new InvalidOperationException("Run this from inside the repository, or pass --root.");
}
