namespace Precept;

/// <summary>
/// Runs once before any test in the declaring class. The method must be <see langword="static"/>.
/// Reqnroll's generator maps <c>FeatureSetup</c> onto this.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class BeforeSuiteAttribute : Attribute;

/// <summary>
/// Runs once after every test in the declaring class has finished, even if tests failed.
/// The method must be <see langword="static"/>. One that throws fails the run and no test.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class AfterSuiteAttribute : Attribute;

/// <summary>Runs before each test in the declaring class.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class BeforeTestAttribute : Attribute;

/// <summary>
/// Runs after each test in the declaring class, even when the test failed. Cleanup failures
/// are reported alongside the test result rather than replacing it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AfterTestAttribute : Attribute;
