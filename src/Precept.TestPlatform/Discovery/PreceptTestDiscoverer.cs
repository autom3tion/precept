namespace Precept.TestPlatform.Discovery;

/// <summary>
/// Builds the test model by reflecting over an assembly. Everything the runner needs — hooks,
/// categories, retry and timeout policy, data rows — is resolved here, once, before execution starts.
/// </summary>
internal static class PreceptTestDiscoverer
{
    public static IReadOnlyList<PreceptTestClass> Discover(Assembly assembly, PreceptSettings settings)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(settings);

        var classes = new List<PreceptTestClass>();

        foreach (var type in LoadTypes(assembly))
        {
            if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition)
            {
                continue;
            }

            if (type.GetCustomAttribute<TestSuiteAttribute>(inherit: true) is null)
            {
                continue;
            }

            var testClass = BuildClass(type, settings);
            if (testClass.Tests.Count > 0)
            {
                classes.Add(testClass);
            }
        }

        return classes;
    }

    /// <summary>
    /// Builds the model for a single type, whether or not it carries <see cref="TestSuiteAttribute"/>.
    /// The framework's own tests use this to exercise validation rules against one type at a time.
    /// </summary>
    internal static PreceptTestClass DiscoverType(Type type, PreceptSettings settings)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(settings);
        return BuildClass(type, settings);
    }

    private static PreceptTestClass BuildClass(Type type, PreceptSettings settings)
    {
        var methods = MethodsOf(type);
        var feature = type.GetCustomAttribute<TestSuiteAttribute>(inherit: true);

        var classIgnore = type.GetCustomAttribute<IgnoreAttribute>(inherit: true);
        var classCategories = type.GetCustomAttributes<TestCategoryAttribute>(inherit: true).Select(a => a.Name).ToArray();
        var classNonParallel = type.GetCustomAttribute<NonParallelizableAttribute>(inherit: true) is not null;
        var classRetry = type.GetCustomAttribute<RetryAttribute>(inherit: true);
        var classTimeout = type.GetCustomAttribute<TimeoutAttribute>(inherit: true);
        var classSource = type.GetCustomAttribute<TestSourceAttribute>(inherit: false);

        var testClass = new PreceptTestClass
        {
            Type = type,
            SuiteName = feature?.DisplayName ?? type.FullName ?? type.Name,
            SuiteDescription = Narrative(feature?.Description),
            NonParallelizable = classNonParallel,
            BeforeFeature = FindHook<BeforeSuiteAttribute>(methods, mustBeStatic: true, type),
            AfterFeature = FindHook<AfterSuiteAttribute>(methods, mustBeStatic: true, type),
            BeforeScenario = FindHook<BeforeTestAttribute>(methods, mustBeStatic: false, type),
            AfterScenario = FindHook<AfterTestAttribute>(methods, mustBeStatic: false, type),
        };

        var usedUids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var method in methods)
        {
            // Data rows mark a method as a test on their own, the way [TestCase] does elsewhere in
            // .NET; [Test] alongside them only supplies a display name.
            var test = method.GetCustomAttribute<TestAttribute>(inherit: true);
            var rows = method.GetCustomAttributes<TestCaseAttribute>(inherit: true).ToArray();
            if (test is null && rows.Length == 0)
            {
                continue;
            }

            EnsureRunnable(method);

            var methodIgnore = method.GetCustomAttribute<IgnoreAttribute>(inherit: true);
            var categories = classCategories
                .Concat(method.GetCustomAttributes<TestCategoryAttribute>(inherit: true).Select(a => a.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var retry = method.GetCustomAttribute<RetryAttribute>(inherit: true) ?? classRetry;
            var timeout = method.GetCustomAttribute<TimeoutAttribute>(inherit: true) ?? classTimeout;
            var source = method.GetCustomAttribute<TestSourceAttribute>(inherit: false) ?? classSource;
            var nonParallel = classNonParallel || method.GetCustomAttribute<NonParallelizableAttribute>(inherit: true) is not null;

            var baseName = test?.DisplayName ?? Humanize(method.Name);
            var baseUid = $"{type.FullName}.{method.Name}";
            var location = ResolveSource(method, source);

            if (rows.Length == 0)
            {
                if (method.GetParameters().Length != 0)
                {
                    throw new InvalidOperationException(
                        $"Test '{type.FullName}.{method.Name}' takes parameters but has no [TestCase] to supply them.");
                }

                testClass.Tests.Add(new PreceptTestCase
                {
                    Uid = MakeUnique(baseUid, usedUids),
                    DisplayName = baseName,
                    DeclaringClass = testClass,
                    Method = method,
                    Categories = categories,
                    SkipReason = SkipReasonFrom(classIgnore, methodIgnore),
                    NonParallelizable = nonParallel,
                    MaxAttempts = (retry?.Retries ?? Math.Max(0, settings.DefaultRetries)) + 1,
                    RetryDelayMilliseconds = retry?.DelayMilliseconds ?? 0,
                    TimeoutMilliseconds = timeout?.Milliseconds ?? settings.DefaultTimeoutMilliseconds,
                    SourceFile = location.FilePath,
                    SourceLine = location.Line,
                });

                continue;
            }

            foreach (var row in rows)
            {
                var arguments = CoerceArguments(method, row.Arguments);
                var label = row.DisplayName ?? FormatArguments(arguments);

                testClass.Tests.Add(new PreceptTestCase
                {
                    Uid = MakeUnique($"{baseUid}({label})", usedUids),
                    DisplayName = $"{baseName} ({label})",
                    DeclaringClass = testClass,
                    Method = method,
                    Arguments = arguments,
                    Categories = categories.Concat(row.Categories).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    SkipReason = row.Ignore ?? SkipReasonFrom(classIgnore, methodIgnore),
                    NonParallelizable = nonParallel,
                    MaxAttempts = (retry?.Retries ?? Math.Max(0, settings.DefaultRetries)) + 1,
                    RetryDelayMilliseconds = retry?.DelayMilliseconds ?? 0,
                    TimeoutMilliseconds = timeout?.Milliseconds ?? settings.DefaultTimeoutMilliseconds,
                    SourceFile = location.FilePath,

                    // An Examples row knows its own line in the table; a hand-written [TestCase]
                    // does not, and falls back to the line of the method it decorates.
                    SourceLine = row.SourceLine > 0 ? row.SourceLine : location.Line,
                });
            }
        }

        return testClass;
    }

    /// <summary>
    /// Every method of a class and its bases. Reflection leaves out the private methods of a base
    /// class, and a hook or a test marked there would then never run, with nothing to say so.
    /// </summary>
    private static MethodInfo[] MethodsOf(Type type)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        var methods = new List<MethodInfo>(type.GetMethods(Any | BindingFlags.FlattenHierarchy));

        for (var ancestor = type.BaseType; ancestor is not null && ancestor != typeof(object); ancestor = ancestor.BaseType)
        {
            methods.AddRange(ancestor.GetMethods(Any | BindingFlags.DeclaredOnly).Where(method => method.IsPrivate));
        }

        return [.. methods];
    }

    /// <summary>
    /// Works out where a test was written, so the platform can hand a test explorer somewhere to
    /// navigate to.
    /// <para>
    /// Debug symbols are the reliable answer, and the only one that yields an absolute path: for a
    /// Gherkin scenario Reqnroll's <c>#line</c> directives make the compiler record the
    /// <c>.feature</c> file itself. An explicit <see cref="TestSourceAttribute"/> still wins,
    /// which keeps navigation working for a build without symbols and lets the generator point at
    /// a line the compiler never emitted code for.
    /// </para>
    /// </summary>
    private static PreceptSourceLocation ResolveSource(MethodInfo method, TestSourceAttribute? declared)
    {
        var symbols = PreceptSourceLocator.Locate(method);

        if (declared is null || string.IsNullOrEmpty(declared.FilePath))
        {
            return symbols;
        }

        var (file, matchesSymbols) = PreceptSourceLocator.MakeNavigable(declared.FilePath, symbols.FilePath);

        // A declared line of 0 means 'somewhere in this file'; symbols can sharpen that, but only
        // when they are talking about the same file.
        var line = declared.Line > 0 ? declared.Line : matchesSymbols ? symbols.Line : 0;

        return new PreceptSourceLocation(file, line);
    }

    private static string? SkipReasonFrom(IgnoreAttribute? classIgnore, IgnoreAttribute? methodIgnore)
    {
        if (methodIgnore is not null)
        {
            return methodIgnore.Reason ?? "Ignored.";
        }

        return classIgnore is not null ? classIgnore.Reason ?? "Ignored." : null;
    }

    private static MethodInfo? FindHook<TAttribute>(MethodInfo[] methods, bool mustBeStatic, Type owner)
        where TAttribute : Attribute
    {
        MethodInfo? found = null;

        foreach (var method in methods)
        {
            if (method.GetCustomAttribute<TAttribute>(inherit: true) is null)
            {
                continue;
            }

            if (method.IsStatic != mustBeStatic)
            {
                throw new InvalidOperationException(
                    $"Hook '{owner.FullName}.{method.Name}' marked with [{typeof(TAttribute).Name}] must be " +
                    $"{(mustBeStatic ? "static" : "an instance method")}.");
            }

            if (method.GetParameters().Length != 0)
            {
                throw new InvalidOperationException(
                    $"Hook '{owner.FullName}.{method.Name}' marked with [{typeof(TAttribute).Name}] must be parameterless.");
            }

            EnsureRunnable(method);

            if (found is not null)
            {
                throw new InvalidOperationException(
                    $"Type '{owner.FullName}' has more than one [{typeof(TAttribute).Name}] hook " +
                    $"('{found.DeclaringType?.Name}.{found.Name}' and '{method.DeclaringType?.Name}.{method.Name}'). " +
                    "A hook in a base class counts, even a private one. Keep one and call the other from it.");
            }

            found = method;
        }

        return found;
    }

    private static void EnsureRunnable(MethodInfo method)
    {
        var returnType = method.ReturnType;
        if (returnType == typeof(void) && method.IsDefined(typeof(AsyncStateMachineAttribute), inherit: false))
        {
            throw new InvalidOperationException(
                $"Method '{method.DeclaringType?.FullName}.{method.Name}' is async void. " +
                "Return Task or ValueTask so Precept can await the test or hook and report failures.");
        }

        var isAwaitable =
            returnType == typeof(void) ||
            returnType == typeof(Task) ||
            returnType == typeof(ValueTask) ||
            (returnType.IsGenericType &&
             (returnType.GetGenericTypeDefinition() == typeof(Task<>) || returnType.GetGenericTypeDefinition() == typeof(ValueTask<>)));

        if (!isAwaitable)
        {
            throw new InvalidOperationException(
                $"Method '{method.DeclaringType?.FullName}.{method.Name}' must return void, Task or ValueTask " +
                $"to be used by Precept, but returns '{returnType.Name}'.");
        }

        if (method.IsGenericMethodDefinition)
        {
            throw new InvalidOperationException(
                $"Method '{method.DeclaringType?.FullName}.{method.Name}' is generic and cannot be used as a Precept test or hook.");
        }
    }

    /// <summary>
    /// Converts row values to the parameter types the method actually declares. Gherkin example
    /// values arrive as strings, so an <c>int</c> parameter needs the conversion done here rather
    /// than blowing up inside <see cref="MethodBase.Invoke(object, object[])"/>.
    /// </summary>
    private static object?[] CoerceArguments(MethodInfo method, object?[] arguments)
    {
        var parameters = method.GetParameters();
        if (parameters.Length != arguments.Length)
        {
            throw new InvalidOperationException(
                $"Test '{method.DeclaringType?.FullName}.{method.Name}' takes {parameters.Length} parameter(s) " +
                $"but a [TestCase] supplies {arguments.Length}.");
        }

        var coerced = new object?[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            coerced[i] = Coerce(arguments[i], parameters[i].ParameterType, method, parameters[i].Name);
        }

        return coerced;
    }

    private static object? Coerce(object? value, Type target, MethodInfo method, string? parameterName)
    {
        var underlying = Nullable.GetUnderlyingType(target) ?? target;

        if (value is null)
        {
            if (underlying.IsValueType && Nullable.GetUnderlyingType(target) is null)
            {
                throw new InvalidOperationException(
                    $"Test '{method.DeclaringType?.FullName}.{method.Name}' parameter '{parameterName}' is " +
                    $"'{target.Name}' and cannot accept a null row value.");
            }

            return null;
        }

        if (underlying.IsInstanceOfType(value))
        {
            return value;
        }

        try
        {
            if (underlying.IsEnum)
            {
                return value is string text
                    ? Enum.Parse(underlying, text, ignoreCase: true)
                    : Enum.ToObject(underlying, value);
            }

            if (underlying == typeof(Guid))
            {
                return Guid.Parse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!);
            }

            if (underlying == typeof(TimeSpan))
            {
                return TimeSpan.Parse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!, System.Globalization.CultureInfo.InvariantCulture);
            }

            if (underlying == typeof(DateTimeOffset))
            {
                return DateTimeOffset.Parse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!, System.Globalization.CultureInfo.InvariantCulture);
            }

            return Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Cannot convert row value '{value}' to '{target.Name}' for parameter '{parameterName}' of " +
                $"'{method.DeclaringType?.FullName}.{method.Name}'.", ex);
        }
    }

    private static string FormatArguments(object?[] arguments) =>
        string.Join(", ", arguments.Select(a => a switch
        {
            null => "null",
            string s => $"\"{s}\"",
            _ => Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture) ?? a.ToString() ?? "?",
        }));

    private static string MakeUnique(string candidate, HashSet<string> used)
    {
        if (used.Add(candidate))
        {
            return candidate;
        }

        for (var i = 2; ; i++)
        {
            var next = $"{candidate}#{i}";
            if (used.Add(next))
            {
                return next;
            }
        }
    }

    /// <summary>
    /// Cleans up a suite's narrative for a report. Gherkin keeps the indentation the lines had under
    /// the <c>Feature:</c> heading, and a destination that renders markdown — ReportPortal does —
    /// turns an indented line into a code block, so the common indent is taken off; relative
    /// indentation inside the narrative survives. An absent narrative arrives as an empty string,
    /// because the generator always writes the argument, and is normalised to null so a reporter has
    /// one thing to check rather than two.
    /// </summary>
    private static string? Narrative(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var lines = description.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var indent = lines
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Min(line => line.Length - line.TrimStart(' ', '\t').Length);

        return string.Join(
            System.Environment.NewLine,
            lines.Select(line => (line.Length >= indent ? line[indent..] : line.TrimStart(' ', '\t')).TrimEnd()));
    }

    /// <summary>Turns <c>ACustomerCanCheckOut</c> into <c>A customer can check out</c>.</summary>
    private static string Humanize(string methodName)
    {
        if (string.IsNullOrEmpty(methodName))
        {
            return methodName;
        }

        var builder = new System.Text.StringBuilder(methodName.Length + 8);
        for (var i = 0; i < methodName.Length; i++)
        {
            var c = methodName[i];
            if (c == '_')
            {
                builder.Append(' ');
                continue;
            }

            if (i > 0 && char.IsUpper(c) && !char.IsUpper(methodName[i - 1]))
            {
                builder.Append(' ').Append(char.ToLowerInvariant(c));
                continue;
            }

            builder.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Every type in the assembly, or an error naming what could not be loaded. The partial answer
    /// reflection offers — the types that did load — is refused on purpose: a test class that
    /// references a missing or mismatched assembly would simply not be among them, and a suite that
    /// lost tests to a bad restore would report green with fewer results and nothing to say why.
    /// Failing the session is loud, and the message says what to fix.
    /// </summary>
    internal static Type[] LoadTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            throw new InvalidOperationException(DescribeLoadFailure(assembly, ex), ex);
        }
    }

    /// <summary>
    /// What a person needs to fix a load failure: how much was lost, from which assembly, and the
    /// loader's own reasons — each distinct one once, since a missing assembly is reported for
    /// every type that referenced it.
    /// </summary>
    internal static string DescribeLoadFailure(Assembly assembly, ReflectionTypeLoadException exception)
    {
        const int Listed = 5;

        var lost = exception.Types.Count(t => t is null);
        var causes = exception.LoaderExceptions
            .Where(e => e is not null)
            .Select(e => e!.Message)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var message = new System.Text.StringBuilder()
            .Append(lost).Append(" type(s) in '").Append(assembly.GetName().Name)
            .Append("' could not be loaded, so its tests cannot be discovered. This is usually a referenced ")
            .Append("assembly missing from the output directory, or present at a different version from the ")
            .Append("one the test project was compiled against — check the restore and the package versions.");

        foreach (var cause in causes.Take(Listed))
        {
            message.Append(System.Environment.NewLine).Append("  - ").Append(cause);
        }

        if (causes.Length > Listed)
        {
            message.Append(System.Environment.NewLine).Append("  - and ").Append(causes.Length - Listed).Append(" more");
        }

        return message.ToString();
    }
}
