using global::Reqnroll;
using global::Reqnroll.Bindings;
using global::Reqnroll.Bindings.CucumberExpressions;
using global::Reqnroll.Bindings.Discovery;
using global::Reqnroll.Bindings.Reflection;
using global::Reqnroll.Configuration;
using global::Reqnroll.Infrastructure;

namespace Precept.Mcp.Steps;

/// <summary>How a step fared against the definitions.</summary>
internal enum StepVerdict
{
    Matched,
    Undefined,
    Ambiguous,
    WrongScope,
    WrongArguments,
}

/// <summary>What Reqnroll made of one step, and the definitions that verdict is about.</summary>
internal sealed record StepMatch(StepVerdict Verdict, IReadOnlyList<IStepDefinitionBinding> Definitions);

/// <summary>
/// The step definitions of a built project, and Reqnroll's own matching over them.
/// </summary>
/// <remarks>
/// The assemblies are read as metadata and never loaded, so nothing of the project runs: not a
/// static constructor, not even the constructor of an attribute. What is read is handed to Reqnroll's
/// <see cref="BindingSourceProcessor"/> in the form it defines for exactly this, and its match service
/// decides, so a verdict here is the one a run would reach.
/// </remarks>
internal sealed class StepBindings : IDisposable
{
    private const BindingFlags AnyMethod =
        BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly BindingRegistry _registry = new();
    private readonly MetadataLoadContext _metadata;
    private readonly StepDefinitionMatchService _matcher;
    private readonly List<IStepDefinitionBinding> _invalid = [];
    private readonly List<string> _errors = [];
    private readonly List<string> _unread = [];

    private StepBindings(string assemblyPath, ReqnrollConfiguration configuration)
    {
        var folder = Path.GetDirectoryName(assemblyPath)!;

        // One file for each name: an assembly the project carries and the framework has as well would
        // be loaded from both, which the context refuses.
        _metadata = new MetadataLoadContext(new PathAssemblyResolver(
            Directory.EnumerateFiles(folder, "*.dll")
                .Concat(FrameworkAssemblies())
                .DistinctBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)));

        _matcher = new StepDefinitionMatchService(_registry, new Converter(_registry), null!, new MatchArgumentCalculator());

        var processor = new Processor(
            new BindingFactory(
                new StepDefinitionRegexCalculator(configuration),
                new CucumberExpressionStepDefinitionBindingBuilderFactory(new CucumberExpressionParameterTypeRegistry(_registry)),
                new CucumberExpressionDetector()),
            this);

        Read(assemblyPath, processor);

        foreach (var name in configuration.AdditionalStepAssemblies)
        {
            var path = Path.Combine(folder, name + ".dll");
            if (File.Exists(path))
            {
                Read(path, processor);
            }
            else
            {
                _errors.Add($"The binding assembly '{name}' is not beside the built project.");
            }
        }

        processor.BuildingCompleted();
    }

    /// <summary>Every definition a run could use.</summary>
    public IReadOnlyList<IStepDefinitionBinding> Definitions => [.. _registry.GetStepDefinitions()];

    /// <summary>Definitions Reqnroll rejects. One is enough for it to fail every scenario.</summary>
    public IReadOnlyList<IStepDefinitionBinding> Invalid => _invalid;

    /// <summary>What else Reqnroll would reject.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>What may hold definitions that are not here, because only running the project would tell.</summary>
    public IReadOnlyList<string> Unread => _unread;

    public static StepBindings Read(string assemblyPath, ReqnrollConfiguration configuration) =>
        new(assemblyPath, configuration);

    /// <summary>Matches a step the way a run does.</summary>
    /// <param name="type">Given, When or Then.</param>
    /// <param name="text">The sentence, without its keyword.</param>
    /// <param name="argument">The step's <see cref="Table"/> or doc string, if it has one.</param>
    /// <param name="scope">Where the step is, or null to leave scopes out of it.</param>
    /// <param name="culture">The culture arguments are converted with.</param>
    public StepMatch Match(StepDefinitionType type, string text, object? argument, StepContext? scope, CultureInfo culture)
    {
        var step = new StepInstance(type, (StepDefinitionKeyword)(int)type, null, text, argument as string, argument as Table, scope);
        var best = _matcher.GetBestMatch(step, culture, out var reason, out var candidates);

        if (best.Success)
        {
            // A lone candidate whose arguments do not fit comes back as a match too, because a run
            // leaves it to the call of the method to fail. Matching it by itself tells the two apart.
            var fits = _matcher.Match(best.StepBinding, step, culture).Success;
            return new StepMatch(fits ? StepVerdict.Matched : StepVerdict.WrongArguments, [best.StepBinding]);
        }

        var verdict = reason switch
        {
            StepDefinitionAmbiguityReason.AmbiguousSteps => StepVerdict.Ambiguous,
            StepDefinitionAmbiguityReason.AmbiguousScopes => StepVerdict.WrongScope,
            _ => candidates.Count > 0 ? StepVerdict.WrongArguments : StepVerdict.Undefined,
        };

        return new StepMatch(verdict, [.. candidates.Select(c => c.StepBinding)]);
    }

    public void Dispose() => _metadata.Dispose();

    /// <summary>The shared frameworks beside the one this server runs on, for types the project's folder does not hold.</summary>
    private static IEnumerable<string> FrameworkAssemblies()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var shared = Path.GetDirectoryName(Path.GetDirectoryName(runtime))!;
        var major = Path.GetFileName(runtime).Split('.')[0] + ".";

        var others = Directory.EnumerateDirectories(shared)
            .Where(framework => framework != Path.GetDirectoryName(runtime))
            .SelectMany(Directory.EnumerateDirectories)
            .Where(version => Path.GetFileName(version).StartsWith(major, StringComparison.Ordinal));

        return new[] { runtime }.Concat(others).SelectMany(folder => Directory.EnumerateFiles(folder, "*.dll"));
    }

    private void Read(string path, Processor processor)
    {
        var assembly = _metadata.LoadFromAssemblyPath(path);
        var lines = SourceLines.Read(path);

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = [.. ex.Types.OfType<Type>()];
        }

        foreach (var type in types)
        {
            try
            {
                Read(type, processor, lines);
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or TypeLoadException or BadImageFormatException)
            {
                _unread.Add($"{type.FullName} ({ex.Message})");
            }
        }
    }

    private void Read(Type type, Processor processor, IReadOnlyDictionary<int, SourceLine> lines)
    {
        // Attributes are inherited by a class, as Reqnroll reads them.
        var attributes = new List<BindingSourceAttribute>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            attributes.AddRange(Describe(current.GetCustomAttributesData(), type.Name));
        }

        if (!attributes.Any(a => a.AttributeType.TypeEquals(typeof(BindingAttribute))))
        {
            return;
        }

        var accepted = processor.ProcessType(new BindingSourceType
        {
            BindingType = Map(type),
            IsAbstract = type.IsAbstract,
            IsClass = type.IsClass,
            IsPublic = type.IsPublic,
            IsNested = type.IsNested,
            IsGenericTypeDefinition = type.IsGenericTypeDefinition,
            Attributes = [.. attributes],
        });

        if (!accepted)
        {
            return;
        }

        foreach (var method in type.GetMethods(AnyMethod))
        {
            var data = method.GetCustomAttributesData();
            var described = Describe(data, $"{type.Name}.{method.Name}").ToArray();
            if (described.Length == 0)
            {
                continue;
            }

            try
            {
                processor.ProcessMethod(new BindingSourceMethod
                {
                    BindingMethod = Describe(method, data, lines),
                    IsPublic = method.IsPublic,
                    IsStatic = method.IsStatic,
                    Attributes = described,
                });
            }
            catch (ArgumentException ex)
            {
                // The expression of a [StepArgumentTransformation] is compiled on the spot.
                _errors.Add($"{type.Name}.{method.Name}: {ex.Message}");
            }
        }

        processor.ProcessTypeDone();
    }

    private static SourceMethod Describe(MethodInfo method, IList<CustomAttributeData> attributes, IReadOnlyDictionary<int, SourceLine> lines)
    {
        var isVoid = method.ReturnType.FullName == "System.Void";

        return new SourceMethod(
            Map(method.DeclaringType!),
            method.Name,
            [.. method.GetParameters().Select(p => new BindingParameter(Map(p.ParameterType), p.Name ?? ""))],
            isVoid ? null : Map(Awaited(method.ReturnType)),
            lines.GetValueOrDefault(method.MetadataToken),
            isVoid && attributes.Any(a => a.AttributeType.FullName == typeof(AsyncStateMachineAttribute).FullName));
    }

    /// <summary>
    /// The type a transformation returns once awaited. Reqnroll unwraps the task itself, but only
    /// from a type of its own runtime, which a task of a project's type is not here.
    /// </summary>
    private static Type Awaited(Type type) =>
        type.IsConstructedGenericType &&
        type.GetGenericTypeDefinition().FullName is "System.Threading.Tasks.Task`1" or "System.Threading.Tasks.ValueTask`1"
            ? type.GenericTypeArguments[0]
            : type;

    /// <summary>The attributes the processor acts on. Hooks are none of its business here.</summary>
    private IEnumerable<BindingSourceAttribute> Describe(IEnumerable<CustomAttributeData> attributes, string owner)
    {
        foreach (var data in attributes)
        {
            Type? known = null;
            try
            {
                for (var type = data.AttributeType; type is not null && known is null; type = type.BaseType)
                {
                    known = type.Assembly.GetName().Name == ReqnrollAssembly.GetName().Name ? ToRuntime(type) : null;
                }
            }
            catch (FileNotFoundException)
            {
                // An attribute out of an assembly that is not here cannot be one of Reqnroll's.
            }

            var isBinding = known == typeof(BindingAttribute);
            if (known is null ||
                !(isBinding ||
                  known == typeof(ScopeAttribute) ||
                  known == typeof(StepArgumentTransformationAttribute) ||
                  typeof(StepDefinitionBaseAttribute).IsAssignableFrom(known)))
            {
                continue;
            }

            // A subclass passes its base a sentence that is in its constructor's code, not in metadata.
            if (!isBinding && data.AttributeType.FullName != known.FullName)
            {
                _unread.Add($"[{data.AttributeType.Name}] on {owner}");
                continue;
            }

            yield return Describe(data, known);
        }
    }

    private static BindingSourceAttribute Describe(CustomAttributeData data, Type known)
    {
        // The parameters and the properties of these attributes share their names.
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var parameters = data.Constructor.GetParameters();
        for (var i = 0; i < parameters.Length; i++)
        {
            values[parameters[i].Name!] = data.ConstructorArguments[i].Value;
        }

        foreach (var argument in data.NamedArguments)
        {
            values[argument.MemberName] = argument.TypedValue.Value;
        }

        if (values.TryGetValue(nameof(StepDefinitionBaseAttribute.ExpressionType), out var kind) && kind is not null)
        {
            values[nameof(StepDefinitionBaseAttribute.ExpressionType)] = (ExpressionType)Convert.ToInt32(kind, CultureInfo.InvariantCulture);
        }

        var expression = values.GetValueOrDefault(nameof(StepDefinitionBaseAttribute.Expression))
            ?? values.GetValueOrDefault(nameof(StepArgumentTransformationAttribute.Regex));

        return new BindingSourceAttribute
        {
            AttributeType = new RuntimeBindingType(known),
            AttributeValues = [new BindingSourceAttributeValueProvider(expression)],
            NamedAttributeValues = values.ToDictionary(
                v => char.ToUpperInvariant(v.Key[0]) + v.Key[1..],
                v => (IBindingSourceAttributeValueProvider)new BindingSourceAttributeValueProvider(v.Value)),
        };
    }

    private static Assembly ReqnrollAssembly => typeof(BindingAttribute).Assembly;

    /// <summary>
    /// The runtime's own type where there is one, because Reqnroll compares with <c>typeof(int)</c>
    /// and converts to it, and a type read as metadata is equal to neither.
    /// </summary>
    private static IBindingType Map(Type type) =>
        ToRuntime(type) is { } runtime ? new RuntimeBindingType(runtime)
            : type.IsEnum ? new ProjectEnum(type)
            : new ProjectType(type);

    /// <summary>Only the framework's and Reqnroll's types: looking up any other would load the project.</summary>
    private static Type? ToRuntime(Type type)
    {
        if (type.IsGenericParameter || type.IsByRef || type.IsPointer)
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetArrayRank() == 1 ? ToRuntime(type.GetElementType()!)?.MakeArrayType() : null;
        }

        if (type.IsConstructedGenericType)
        {
            var arguments = type.GenericTypeArguments.Select(ToRuntime).ToArray();
            return arguments.Contains(null) ? null : ToRuntime(type.GetGenericTypeDefinition())?.MakeGenericType(arguments!);
        }

        var assembly = type.Assembly.GetName().Name!;
        if (assembly == ReqnrollAssembly.GetName().Name)
        {
            return ReqnrollAssembly.GetType(type.FullName!);
        }

        return assembly.StartsWith("System.", StringComparison.Ordinal)
            ? Type.GetType($"{type.FullName}, {assembly}", throwOnError: false)
            : null;
    }

    /// <summary>A method as it was read, with the line it is on.</summary>
    internal sealed class SourceMethod(
        IBindingType type,
        string name,
        IReadOnlyList<IBindingParameter> parameters,
        IBindingType? returnType,
        SourceLine? line,
        bool isAsyncVoid) : BindingMethod(type, name, parameters, returnType)
    {
        public SourceLine? Line { get; } = line;

        public bool IsAsyncVoid { get; } = isAsyncVoid;
    }

    private sealed class ProjectType(Type type)
        : BindingType(type.Name, type.FullName ?? type.Name, type.Assembly.GetName().Name!)
    {
        public Type Type { get; } = type;
    }

    /// <summary>Still a <see cref="RuntimeBindingType"/>: that is where Reqnroll looks for enums to name in an expression.</summary>
    private sealed class ProjectEnum(Type type) : RuntimeBindingType(type);

    private sealed class Processor(IBindingFactory factory, StepBindings owner) : BindingSourceProcessor(factory)
    {
        protected override void ProcessStepDefinitionBinding(IStepDefinitionBinding stepDefinitionBinding)
        {
            // The match service throws on an invalid one, and it could match nothing anyway.
            if (stepDefinitionBinding.IsValid)
            {
                owner._registry.RegisterStepDefinitionBinding(stepDefinitionBinding);
            }
            else
            {
                owner._invalid.Add(stepDefinitionBinding);
            }
        }

        protected override void ProcessHookBinding(IHookBinding hookBinding)
        {
        }

        protected override void ProcessStepArgumentTransformationBinding(IStepArgumentTransformationBinding stepArgumentTransformationBinding) =>
            owner._registry.RegisterStepArgumentTransformationBinding(stepArgumentTransformationBinding);

        protected override void OnValidationError(BindingValidationResult validationResult, bool genericBindingError)
        {
            if (genericBindingError)
            {
                owner._errors.AddRange(validationResult.ErrorMessages);
            }
        }

        // Reqnroll finds an async void method through reflection, which it cannot do on this one.
        protected override BindingValidationResult ValidateMethod(BindingSourceMethod bindingSourceMethod) =>
            base.ValidateMethod(bindingSourceMethod) +
            (bindingSourceMethod.BindingMethod is SourceMethod { IsAsyncVoid: true }
                ? BindingValidationResult.Error($"{bindingSourceMethod} is async void. Return a Task.")
                : BindingValidationResult.Valid);
    }

    /// <summary>
    /// Reqnroll's converter, with an answer for the project's own types. Its own is to try the
    /// conversion, which needs the type to be loaded.
    /// </summary>
    private sealed class Converter(IBindingRegistry registry)
        : StepArgumentTypeConverter(null!, registry, null!, null!), IStepArgumentTypeConverter
    {
        bool IStepArgumentTypeConverter.CanConvert(object value, IBindingType typeToConvertTo, CultureInfo cultureInfo)
        {
            var type = typeToConvertTo switch
            {
                ProjectEnum projectEnum => projectEnum.Type,
                ProjectType projectType => projectType.Type,
                _ => null,
            };

            if (type is null)
            {
                return CanConvert(value, typeToConvertTo, cultureInfo);
            }

            if (GetMatchingStepTransformation(value, typeToConvertTo, traceWarning: false) is not null)
            {
                return true;
            }

            if (value is not string text)
            {
                return false;
            }

            if (type.IsConstructedGenericType && type.GetGenericTypeDefinition().FullName == typeof(Nullable<>).FullName)
            {
                type = type.GenericTypeArguments[0];
            }

            return type.IsEnum ? IsEnumValue(type, text) : HasTypeConverter(type);
        }

        /// <summary>What <see cref="Enum.Parse(Type, string, bool)"/> accepts, after Reqnroll has dropped the spaces.</summary>
        private static bool IsEnumValue(Type type, string text)
        {
            text = text.Replace(" ", "", StringComparison.Ordinal);
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            {
                return true;
            }

            var names = type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return text.Split(',').All(names.Contains);
        }

        /// <summary>Whether it accepts this very value only the converter could say, so it is believed.</summary>
        private static bool HasTypeConverter(Type? type)
        {
            for (; type is not null; type = type.BaseType)
            {
                if (type.GetCustomAttributesData().Any(a => a.AttributeType.FullName == typeof(TypeConverterAttribute).FullName))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
