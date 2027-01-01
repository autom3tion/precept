namespace Precept.Analyzers;

/// <summary>
/// Reports an assertion whose task is thrown away. Such an assertion cannot fail the test, and the
/// compiler's own warning (CS4014) covers async methods only, so in a <c>void</c> test nothing said so.
/// </summary>
/// <remarks>
/// What counts as an assertion is its shape, not a list of names: anything that hands back a task and
/// is called on a <c>Subject&lt;T&gt;</c>. A module's assertions and a suite's own are covered the day
/// they are written.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnawaitedAssertionAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The id a project names to suppress the rule or change its severity.</summary>
    public const string DiagnosticId = "PRECEPT001";

    // A warning, like CS4014, and not an error: upgrading to a minor release must not break a build.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        "An assertion is not awaited",
        "This assertion is not awaited, so it cannot fail the test. Write 'await' in front of it and make the method 'async Task'.",
        "Usage",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: "https://autom3tion.github.io/precept-docs/assertions.html#a-missing-await");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            if (AssertionTypes.Find(start.Compilation) is { } types)
            {
                start.RegisterOperationAction(operation => Analyze(operation, types), OperationKind.ExpressionStatement);
            }
        });
    }

    /// <summary>
    /// A value is thrown away in one place only: an expression statement, which is also what the body
    /// of a <c>void</c> lambda or expression-bodied method is. Awaited, returned, assigned or passed
    /// on, the assertion is an operand of something else and is never looked at.
    /// </summary>
    private static void Analyze(OperationAnalysisContext context, AssertionTypes types)
    {
        var discarded = ((IExpressionStatementOperation)context.Operation).Operation;

        // Two wrappers hand the same task on, and throwing away what they return throws it away too.
        while (true)
        {
            if (discarded is IConditionalAccessOperation conditional)
            {
                discarded = conditional.WhenNotNull;
            }
            else if (discarded is IInvocationOperation { TargetMethod.Name: "ConfigureAwait", Instance: { } task })
            {
                discarded = task;
            }
            else
            {
                break;
            }
        }

        if (discarded is IInvocationOperation invocation && types.IsAssertion(invocation))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Syntax.GetLocation()));
        }
    }

    private sealed class AssertionTypes
    {
        private readonly INamedTypeSymbol _assert;
        private readonly INamedTypeSymbol _subject;
        private readonly ImmutableArray<INamedTypeSymbol> _tasks;

        private AssertionTypes(INamedTypeSymbol assert, INamedTypeSymbol subject, ImmutableArray<INamedTypeSymbol> tasks)
        {
            _assert = assert;
            _subject = subject;
            _tasks = tasks;
        }

        /// <summary>Null in a project that does not reference Precept's assertions.</summary>
        public static AssertionTypes? Find(Compilation compilation)
        {
            if (compilation.GetTypeByMetadataName("Precept.Assert") is not { } assert ||
                compilation.GetTypeByMetadataName("Precept.Assertions.Subject`1") is not { } subject)
            {
                return null;
            }

            var tasks = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
            foreach (var name in new[] { "Task", "Task`1", "ValueTask", "ValueTask`1" })
            {
                if (compilation.GetTypeByMetadataName("System.Threading.Tasks." + name) is { } task)
                {
                    tasks.Add(task);
                }
            }

            return new AssertionTypes(assert, subject, tasks.ToImmutable());
        }

        public bool IsAssertion(IInvocationOperation invocation)
        {
            var method = invocation.TargetMethod;

            return _tasks.Any(task => Is(method.ReturnType, task)) &&
                (IsCalledOnSubject(invocation) || Is(method.ContainingType, _assert));
        }

        /// <summary>
        /// The subject is the first parameter of a classic extension method, and the instance both of
        /// <c>ExpectAsync</c> and of a member of a C# 14 extension block.
        /// </summary>
        private bool IsCalledOnSubject(IInvocationOperation invocation) =>
            Is(invocation.Instance?.Type, _subject) ||
            (invocation.TargetMethod is { IsExtensionMethod: true } method &&
                Is((method.ReducedFrom ?? method).OriginalDefinition.Parameters[0].Type, _subject));

        private static bool Is(ITypeSymbol? type, INamedTypeSymbol definition) =>
            SymbolEqualityComparer.Default.Equals(type?.OriginalDefinition, definition);
    }
}
