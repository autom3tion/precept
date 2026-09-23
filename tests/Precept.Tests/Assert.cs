namespace Precept.Tests;

/// <summary>
/// The handful of assertions these tests need. Precept deliberately has no assertion library of its
/// own, and pulling one in just to test the framework would add a dependency for no benefit.
/// </summary>
internal static class Check
{
    public static void True(bool condition, string because)
    {
        if (!condition)
        {
            throw new PreceptAssertionException($"Expected true: {because}");
        }
    }

    public static void False(bool condition, string because) => True(!condition, because);

    public static void Equal<T>(T expected, T actual, string because)
    {
        // Arrays in C# don't have value-based equality by default; compare element-by-element.
        // But exclude strings, which are technically char arrays but should compare by value.
        if (typeof(T).IsArray && typeof(T) != typeof(string))
        {
            var expectedArray = (Array)(object)expected!;
            var actualArray = (Array)(object)actual!;

            if (expectedArray.Length != actualArray.Length)
            {
                throw new PreceptAssertionException($"Expected {Format(expected)} but got {Format(actual)}: {because}");
            }

            for (int i = 0; i < expectedArray.Length; i++)
            {
                if (!EqualityComparer<object>.Default.Equals(expectedArray.GetValue(i), actualArray.GetValue(i)))
                {
                    throw new PreceptAssertionException($"Expected {Format(expected)} but got {Format(actual)}: {because}");
                }
            }

            return;
        }

        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new PreceptAssertionException($"Expected {Format(expected)} but got {Format(actual)}: {because}");
        }
    }

    public static void Contains(string expected, string actual, string because)
    {
        if (!actual.Contains(expected, StringComparison.Ordinal))
        {
            throw new PreceptAssertionException($"Expected '{actual}' to contain '{expected}': {because}");
        }
    }

    public static T Throws<T>(Action action, string because)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T expected)
        {
            return expected;
        }
        catch (Exception other)
        {
            throw new PreceptAssertionException(
                $"Expected {typeof(T).Name} but got {other.GetType().Name} ('{other.Message}'): {because}");
        }

        throw new PreceptAssertionException($"Expected {typeof(T).Name} but nothing was thrown: {because}");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action, string because)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T expected)
        {
            return expected;
        }
        catch (Exception other)
        {
            throw new PreceptAssertionException(
                $"Expected {typeof(T).Name} but got {other.GetType().Name} ('{other.Message}'): {because}");
        }

        throw new PreceptAssertionException($"Expected {typeof(T).Name} but nothing was thrown: {because}");
    }

    private static string Format<T>(T value) => value switch
    {
        null => "null",
        string s => $"\"{s}\"",
        _ => value.ToString() ?? "?",
    };
}
