using System.CodeDom;
using System.Collections.Generic;
using System.Linq;
using Gherkin.Ast;
using Reqnroll.Generator;
using Reqnroll.Generator.CodeDom;
using Reqnroll.Generator.UnitTestProvider;

namespace Precept.Reqnroll.Generator
{
    /// <summary>
    /// Decorates the classes Reqnroll builds from <c>.feature</c> files with Precept attributes.
    /// Reqnroll owns the shape of the generated code; this type only decides which attributes and
    /// which async modifiers go on it.
    /// </summary>
    public class PreceptGeneratorProvider : IUnitTestGeneratorProvider
    {
        private const string FeatureAttribute = "Precept.PreceptFeatureAttribute";
        private const string ScenarioAttribute = "Precept.PreceptScenarioAttribute";
        private const string RowAttribute = "Precept.PreceptRowAttribute";
        private const string CategoryAttribute = "Precept.PreceptCategoryAttribute";
        private const string IgnoreAttribute = "Precept.PreceptIgnoreAttribute";
        private const string NonParallelizableAttribute = "Precept.PreceptNonParallelizableAttribute";
        private const string SourceAttribute = "Precept.PreceptSourceAttribute";
        private const string BeforeFeatureAttribute = "Precept.PreceptBeforeFeatureAttribute";
        private const string AfterFeatureAttribute = "Precept.PreceptAfterFeatureAttribute";
        private const string BeforeScenarioAttribute = "Precept.PreceptBeforeScenarioAttribute";
        private const string AfterScenarioAttribute = "Precept.PreceptAfterScenarioAttribute";

        private readonly CodeDomHelper _codeDomHelper;

        /// <summary>
        /// Example rows still waiting to be claimed by a <see cref="SetRow"/> call, per outline
        /// method. Reqnroll hands rows over one at a time without saying which row it is on, so the
        /// line numbers have to be tracked alongside.
        /// </summary>
        private readonly Dictionary<CodeMemberMethod, List<TableRow>> _pendingExampleRows =
            new Dictionary<CodeMemberMethod, List<TableRow>>();

        public PreceptGeneratorProvider(CodeDomHelper codeDomHelper)
        {
            _codeDomHelper = codeDomHelper;
        }

        /// <summary>
        /// Precept supports example rows natively and runs features in parallel, so Reqnroll may
        /// generate one test per <c>Examples</c> row instead of a loop.
        /// </summary>
        public UnitTestGeneratorTraits GetTraits() =>
            UnitTestGeneratorTraits.RowTests | UnitTestGeneratorTraits.ParallelExecution;

        public void SetTestClass(TestClassGenerationContext generationContext, string featureTitle, string featureDescription)
        {
            _codeDomHelper.AddAttribute(
                generationContext.TestClass,
                FeatureAttribute,
                new CodeAttributeArgument(new CodePrimitiveExpression(featureTitle)),
                new CodeAttributeArgument("Description", new CodePrimitiveExpression(featureDescription ?? string.Empty)));

            // Point IDE navigation at the .feature file rather than at generated code.
            AddSource(generationContext, generationContext.TestClass, LineOf(generationContext.Document?.ReqnrollFeature));
        }

        public void SetTestClassCategories(TestClassGenerationContext generationContext, IEnumerable<string> featureCategories) =>
            AddCategories(generationContext.TestClass, featureCategories);

        public void SetTestClassIgnore(TestClassGenerationContext generationContext) =>
            _codeDomHelper.AddAttribute(generationContext.TestClass, IgnoreAttribute);

        public void SetTestClassNonParallelizable(TestClassGenerationContext generationContext) =>
            _codeDomHelper.AddAttribute(generationContext.TestClass, NonParallelizableAttribute);

        public void SetTestMethodNonParallelizable(TestClassGenerationContext generationContext, CodeMemberMethod testMethod) =>
            _codeDomHelper.AddAttribute(testMethod, NonParallelizableAttribute);

        public void SetTestClassInitializeMethod(TestClassGenerationContext generationContext)
        {
            var method = generationContext.TestClassInitializeMethod;
            method.Attributes |= MemberAttributes.Static;
            _codeDomHelper.AddAttribute(method, BeforeFeatureAttribute);
        }

        public void SetTestClassCleanupMethod(TestClassGenerationContext generationContext)
        {
            var method = generationContext.TestClassCleanupMethod;
            method.Attributes |= MemberAttributes.Static;
            _codeDomHelper.AddAttribute(method, AfterFeatureAttribute);
        }

        public void SetTestInitializeMethod(TestClassGenerationContext generationContext)
        {
            var method = generationContext.TestInitializeMethod;
            _codeDomHelper.AddAttribute(method, BeforeScenarioAttribute);
        }

        public void SetTestCleanupMethod(TestClassGenerationContext generationContext)
        {
            var method = generationContext.TestCleanupMethod;
            _codeDomHelper.AddAttribute(method, AfterScenarioAttribute);
        }

        public void SetTestMethod(TestClassGenerationContext generationContext, CodeMemberMethod testMethod, string friendlyTestName)
        {
            AddAttributeOnce(
                testMethod,
                ScenarioAttribute,
                new CodeAttributeArgument(new CodePrimitiveExpression(friendlyTestName)));

            // The scenario's own line, so a test explorer opens the Gherkin at the right heading.
            AddSource(generationContext, testMethod, LineOf(generationContext.CurrentScenarioDefinition?.ScenarioDefinition));
        }

        public void SetTestMethodCategories(TestClassGenerationContext generationContext, CodeMemberMethod testMethod, IEnumerable<string> scenarioCategories) =>
            AddCategories(testMethod, scenarioCategories);

        public void SetTestMethodIgnore(TestClassGenerationContext generationContext, CodeMemberMethod testMethod) =>
            _codeDomHelper.AddAttribute(testMethod, IgnoreAttribute);

        /// <summary>
        /// Marks a scenario outline's method as the container for its example rows. The rows
        /// themselves arrive through <see cref="SetRow"/>.
        /// </summary>
        public void SetRowTest(TestClassGenerationContext generationContext, CodeMemberMethod testMethod, string scenarioTitle) =>
            SetTestMethod(generationContext, testMethod, scenarioTitle);

        public void SetRow(
            TestClassGenerationContext generationContext,
            CodeMemberMethod testMethod,
            IEnumerable<string> arguments,
            IEnumerable<string> tags,
            bool isIgnored)
        {
            var attribute = new CodeAttributeDeclaration(_codeDomHelper.GetGlobalizedName(RowAttribute));

            var argumentList = arguments?.ToArray() ?? new string[0];
            foreach (var argument in argumentList)
            {
                attribute.Arguments.Add(new CodeAttributeArgument(new CodePrimitiveExpression(argument)));
            }

            // Reqnroll's outline methods end with a 'string[] exampleTags' parameter, which is not
            // part of 'arguments'. It has to be supplied positionally on every row, null included,
            // or the row would not match the method signature.
            var tagList = tags?.ToArray() ?? new string[0];
            attribute.Arguments.Add(new CodeAttributeArgument(
                tagList.Length == 0
                    ? (CodeExpression)new CodeCastExpression(
                        new CodeTypeReference(typeof(string[])),
                        new CodePrimitiveExpression(null))
                    : new CodeArrayCreateExpression(
                        typeof(string),
                        tagList.Select(t => (CodeExpression)new CodePrimitiveExpression(t)).ToArray())));

            // Name the row after its example values so reports read like the Examples table, rather
            // than exposing Reqnroll's internal pickle index.
            var label = BuildRowLabel(testMethod, argumentList);
            if (!string.IsNullOrEmpty(label))
            {
                attribute.Arguments.Add(new CodeAttributeArgument("DisplayName", new CodePrimitiveExpression(label)));
            }

            if (tagList.Length > 0)
            {
                attribute.Arguments.Add(new CodeAttributeArgument(
                    "Categories",
                    new CodeArrayCreateExpression(
                        typeof(string),
                        tagList.Select(t => (CodeExpression)new CodePrimitiveExpression(t)).ToArray())));
            }

            if (isIgnored)
            {
                attribute.Arguments.Add(new CodeAttributeArgument(
                    "Ignore",
                    new CodePrimitiveExpression("Ignored by an @ignore tag on the example row.")));
            }

            // Give the row its own line in the Examples table, so selecting one row in a test
            // explorer opens the table at that row rather than at the scenario heading.
            var rowLine = LineOf(ClaimExampleRow(generationContext, testMethod, argumentList));
            if (rowLine > 0)
            {
                attribute.Arguments.Add(new CodeAttributeArgument("SourceLine", new CodePrimitiveExpression(rowLine)));
            }

            testMethod.CustomAttributes.Add(attribute);
        }

        /// <summary>
        /// Used when Reqnroll generates one method per example row rather than one method with
        /// rows attached. Precept reports the row through the scenario's display name.
        /// </summary>
        public void SetTestMethodAsRow(
            TestClassGenerationContext generationContext,
            CodeMemberMethod testMethod,
            string scenarioTitle,
            string exampleSetName,
            string variantName,
            IEnumerable<KeyValuePair<string, string>> arguments)
        {
            var label = string.IsNullOrEmpty(exampleSetName) ? variantName : exampleSetName + " " + variantName;
            var displayName = string.IsNullOrEmpty(label) ? scenarioTitle : scenarioTitle + ": " + label;

            AddAttributeOnce(
                testMethod,
                ScenarioAttribute,
                new CodeAttributeArgument(new CodePrimitiveExpression(displayName)));

            AddSource(generationContext, testMethod, LineOf(generationContext.CurrentScenarioDefinition?.ScenarioDefinition));
        }

        public void FinalizeTestClass(TestClassGenerationContext generationContext)
        {
            // Nothing to add: Precept needs no assembly-level fixture or collection definition, because
            // the runner owns the test-run lifecycle itself.
        }

        public void MarkCodeMethodInvokeExpressionAsAwait(CodeMethodInvokeExpression expression) =>
            _codeDomHelper.MarkCodeMethodInvokeExpressionAsAwait(expression);

        /// <summary>
        /// Records where in the <c>.feature</c> file a generated member came from. The path stays
        /// project-relative: generated code is rebuilt per machine, and Precept's runner turns it back
        /// into an absolute path using the debug symbols of the test assembly.
        /// </summary>
        private void AddSource(TestClassGenerationContext generationContext, CodeTypeMember member, int line)
        {
            var featureFile = generationContext.FeatureFileInput?.ProjectRelativePath;
            if (string.IsNullOrEmpty(featureFile))
            {
                return;
            }

            AddAttributeOnce(
                member,
                SourceAttribute,
                new CodeAttributeArgument(new CodePrimitiveExpression(featureFile)),
                new CodeAttributeArgument(new CodePrimitiveExpression(line)));
        }

        /// <summary>
        /// Adds an attribute unless the member already carries it. Reqnroll may route a member
        /// through more than one provider callback, and none of Precept's attributes allow duplicates.
        /// </summary>
        private void AddAttributeOnce(CodeTypeMember member, string attributeName, params CodeAttributeArgument[] arguments)
        {
            var globalized = _codeDomHelper.GetGlobalizedName(attributeName);

            foreach (CodeAttributeDeclaration existing in member.CustomAttributes)
            {
                if (existing.Name == globalized || existing.Name == attributeName)
                {
                    return;
                }
            }

            _codeDomHelper.AddAttribute(member, attributeName, arguments);
        }

        /// <summary>
        /// Pairs a <see cref="SetRow"/> call with the <c>Examples</c> row it came from. Reqnroll
        /// walks the rows in order, but the row values are checked anyway so that a mismatch
        /// degrades to 'line unknown' rather than to a wrong line.
        /// </summary>
        private TableRow ClaimExampleRow(
            TestClassGenerationContext generationContext,
            CodeMemberMethod testMethod,
            string[] arguments)
        {
            List<TableRow> pending;
            if (!_pendingExampleRows.TryGetValue(testMethod, out pending))
            {
                // Read Examples off the base Scenario type rather than through the context's
                // ScenarioOutline property, which casts and would throw on anything else.
                var outline = generationContext.CurrentScenarioDefinition?.ScenarioDefinition as Scenario;
                var examples = outline?.Examples;
                pending = examples == null
                    ? new List<TableRow>()
                    : examples.Where(e => e.TableBody != null).SelectMany(e => e.TableBody).ToList();

                _pendingExampleRows[testMethod] = pending;
            }

            for (var i = 0; i < pending.Count; i++)
            {
                if (!Matches(pending[i], arguments))
                {
                    continue;
                }

                var row = pending[i];

                // Rows are consumed in order; anything skipped over cannot match a later call either.
                pending.RemoveRange(0, i + 1);
                return row;
            }

            return null;
        }

        /// <summary>
        /// True when the row's cells are the leading values of a <see cref="SetRow"/> argument list.
        /// Reqnroll appends its own pickle index after the cells, so only the prefix is compared.
        /// </summary>
        private static bool Matches(TableRow row, string[] arguments)
        {
            var cells = row.Cells == null ? new TableCell[0] : row.Cells.ToArray();
            if (cells.Length > arguments.Length)
            {
                return false;
            }

            for (var i = 0; i < cells.Length; i++)
            {
                if (cells[i].Value != arguments[i])
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The 1-based line a Gherkin node starts on, or 0 when it is not known.</summary>
        private static int LineOf(IHasLocation node)
        {
            if (node == null)
            {
                return 0;
            }

            var line = node.Location.Line;
            return line < 1 ? 0 : line;
        }

        /// <summary>
        /// Builds a <c>left=1, right=2</c> style label by pairing row values with the parameter
        /// names they feed, skipping Reqnroll's internal bookkeeping parameters.
        /// </summary>
        private static string BuildRowLabel(CodeMemberMethod testMethod, string[] arguments)
        {
            var parts = new List<string>(arguments.Length);

            for (var i = 0; i < arguments.Length && i < testMethod.Parameters.Count; i++)
            {
                var name = testMethod.Parameters[i].Name ?? string.Empty;
                if (name.StartsWith("@", System.StringComparison.Ordinal))
                {
                    name = name.Substring(1);
                }

                if (name.StartsWith("__", System.StringComparison.Ordinal))
                {
                    continue;
                }

                parts.Add(name + "=" + arguments[i]);
            }

            return string.Join(", ", parts);
        }

        private void AddCategories(CodeTypeMember member, IEnumerable<string> categories)
        {
            if (categories == null)
            {
                return;
            }

            foreach (var category in categories)
            {
                _codeDomHelper.AddAttribute(
                    member,
                    CategoryAttribute,
                    new CodeAttributeArgument(new CodePrimitiveExpression(category)));
            }
        }
    }
}
