// Not in GlobalUsings.cs: Roslyn's names clash with several others in this project.
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Precept.Analyzers;
using Diagnostic = Microsoft.CodeAnalysis.Diagnostic;

namespace Precept.Tests;

/// <summary>
/// Covers PRECEPT001: every way of throwing an assertion's task away is reported, and every way of
/// using it is not. The silent half matters as much, because a suite with warnings as errors cannot
/// build past a false one.
/// </summary>
[TestSuite("Un-awaited assertion analyzer")]
[TestCategory("unit")]
public class UnawaitedAssertionAnalyzerTests
{
    [Test("An assertion whose task is discarded is reported")]
    [TestCase("void M() { Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "In a void method")]
    [TestCase("void M() => Assert.That(1).ToBeEqualAsync(2);", DisplayName = "As the body of a void method")]
    [TestCase("Task M() { Assert.That(1).ToBeEqualAsync(2); return Task.CompletedTask; }", DisplayName = "In a method that returns a task without being async")]
    [TestCase("async Task M() { await Task.Yield(); Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "In an async method")]
    [TestCase("void M() { Action a = () => Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "In a lambda that returns nothing")]
    [TestCase("void M() { void Local() => Assert.That(1).ToBeEqualAsync(2); Local(); }", DisplayName = "In a local function")]
    [TestCase("void M() { if (true) Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "Under an if")]
    [TestCase("void M() { Assert.That(1).Not.Within(TimeSpan.Zero).Because(\"x\").ToBeEqualAsync(2); }", DisplayName = "Behind modifiers")]
    [TestCase("void M() { var s = Assert.That(1); s.ToBeEqualAsync(2); }", DisplayName = "On a subject held in a variable")]
    [TestCase("void M(Subject<int>? s) { s?.ToBeEqualAsync(2); }", DisplayName = "Behind a null-conditional")]
    [TestCase("void M() { AssertionExtensions.ToBeEqualAsync(Assert.That(1), 2); }", DisplayName = "Called as a static method")]
    [TestCase("void M() { AssertionExtensions.ToBeEqualAsync(expected: 2, subject: Assert.That(1)); }", DisplayName = "Called with named arguments out of order")]
    [TestCase("void M() { Assert.That(1).ToBeEqualAsync(2).ConfigureAwait(false); }", DisplayName = "With ConfigureAwait")]
    [TestCase("void M() { Assert.That(() => { }).ToThrowAsync<Exception>(); }", DisplayName = "One that returns a value")]
    [TestCase("void M() { Assert.Eventually(() => 1).ToBeEqualAsync(2); }", DisplayName = "Assert.Eventually")]
    [TestCase("void M() { Assert.Eventually(async () => { await Task.Yield(); return 1; }).Within(TimeSpan.Zero).ToBeEqualAsync(2); }", DisplayName = "Assert.Eventually with an async provider")]
    [TestCase("void M() { Assert.MultipleAsync(async () => await Assert.That(1).ToBeEqualAsync(2)); }", DisplayName = "Assert.MultipleAsync")]
    [TestCase("void M(Expectation<int> e) { Assert.That(1).ExpectAsync(e); }", DisplayName = "ExpectAsync")]
    [TestCase("void M(ILocator l) { Assert.That(l).ToBeVisibleAsync(); }", DisplayName = "On a locator")]
    [TestCase("void M(ApiResponse r) { Assert.That(r).ToHaveStatusAsync(200); }", DisplayName = "On a response")]
    [TestCase("void M(ApiResponse r) { Assert.That(r).Status().ToBeEqualAsync(HttpStatusCode.OK); }", DisplayName = "On part of a response")]
    [TestCase("void M() { Assert.That(1).ToBeOddAsync(); }", DisplayName = "One the suite wrote")]
    [TestCase("void M() { Assert.That(1).ToBeEvenAsync(); }", DisplayName = "One the suite wrote in an extension block")]
    [TestCase("void M() { Assert.That(1).ToBeZeroAsync(); }", DisplayName = "One the suite wrote that returns a ValueTask")]
    public async Task Reported(string member) =>
        Check.Equal("PRECEPT001", string.Join(", ", (await AnalyzeAsync(member)).Select(d => d.Id)), member);

    [Test("An assertion whose task is used is not reported")]
    [TestCase("async Task M() { await Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "Awaited")]
    [TestCase("async Task M() => await Assert.That(1).ToBeEqualAsync(2).ConfigureAwait(false);", DisplayName = "Awaited with ConfigureAwait")]
    [TestCase("async Task M() { await Assert.That(() => { }).ToThrowAsync<Exception>(); }", DisplayName = "Awaited without its value")]
    [TestCase("async Task M(Subject<int>? s) { await (s?.ToBeEqualAsync(2) ?? Task.CompletedTask); }", DisplayName = "Awaited behind a null-conditional")]
    [TestCase("Task M() => Assert.That(1).ToBeEqualAsync(2);", DisplayName = "Returned from an expression body")]
    [TestCase("Task M() { return Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "Returned")]
    [TestCase("void M() { Func<Task> f = () => Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "Returned from a lambda")]
    [TestCase("async Task M() { var t = Assert.That(1).ToBeEqualAsync(2); await t; }", DisplayName = "Assigned to a variable")]
    [TestCase("Task? _t; void M() { _t = Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "Assigned to a field")]
    [TestCase("void M() { _ = Assert.That(1).ToBeEqualAsync(2); }", DisplayName = "Discarded on purpose")]
    [TestCase("Task M() => Task.WhenAll(Assert.That(1).ToBeEqualAsync(2), Assert.That(2).ToBeEqualAsync(2));", DisplayName = "Passed to Task.WhenAll")]
    [TestCase("void M() { var l = new List<Task>(); l.Add(Assert.That(1).ToBeEqualAsync(2)); }", DisplayName = "Added to a list")]
    [TestCase("void M() { Assert.That(1).ToBeEqualAsync(2).Wait(); }", DisplayName = "Waited for")]
    [TestCase("void M() { Assert.That(1).ToBeEqualAsync(2).GetAwaiter().GetResult(); }", DisplayName = "Its result taken")]
    [TestCase("async Task M() => await Assert.MultipleAsync(async () => { await Assert.That(1).ToBeEqualAsync(2); });", DisplayName = "Inside Assert.MultipleAsync")]
    [TestCase("async Task M() { await Assert.That(1).ToBeEvenAsync(); }", DisplayName = "One the suite wrote in an extension block")]
    [TestCase("void M() { Assert.That(1).Log(); }", DisplayName = "An extension of a subject that returns nothing")]
    [TestCase("void M() { Task.Delay(1); }", DisplayName = "A discarded task that is not an assertion")]
    public async Task Silent(string member) =>
        Check.Equal("", string.Join(", ", (await AnalyzeAsync(member)).Select(d => d.Id)), member);

    [Test("The warning is on the assertion and links to its documentation")]
    public async Task Location()
    {
        var diagnostic = (await AnalyzeAsync("void M() { Assert.That(1).ToBeEqualAsync(2); }")).Single();

        var text = (await diagnostic.Location.SourceTree!.GetTextAsync()).ToString(diagnostic.Location.SourceSpan);

        Check.Equal("Assert.That(1).ToBeEqualAsync(2)", text, "the text underlined");
        Check.Equal(DiagnosticSeverity.Warning, diagnostic.Severity, "severity");
        Check.Equal(
            "https://autom3tion.github.io/precept-docs/assertions.html#a-missing-await",
            diagnostic.Descriptor.HelpLinkUri,
            "help link");
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string member)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Net;
            using System.Threading.Tasks;
            using Microsoft.Playwright;
            using Precept;
            using Precept.Api;
            using Precept.Assertions;
            using Precept.Web;

            class C
            {
                {{member}}
            }

            static class SuiteAssertions
            {
                public static Task ToBeOddAsync(this Subject<int> subject) => subject.ToSatisfyAsync(x => x % 2 == 1, "be odd");

                public static async ValueTask ToBeZeroAsync(this Subject<int> subject) => await subject.ToBeEqualAsync(0);

                public static void Log(this Subject<int> subject) { }

                extension(Subject<int> subject)
                {
                    public Task ToBeEvenAsync() => subject.ToSatisfyAsync(x => x % 2 == 0, "be even");
                }
            }
            """;

        var compilation = CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        // A snippet that does not compile has no operation to look at, and would pass as silent.
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Check.True(errors.Count == 0, $"the snippet compiles: {string.Join("; ", errors)}");

        return await compilation
            .WithAnalyzers([new UnawaitedAssertionAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();
    }

    /// <summary>
    /// What this suite itself runs on. The dashboard's page is left out because it compiles some of
    /// Core's types into itself, and naming one would be ambiguous.
    /// </summary>
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) != "Precept.Dashboard.Client.dll")
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];
}
