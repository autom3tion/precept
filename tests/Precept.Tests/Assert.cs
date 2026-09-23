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
        // Arrays compare by reference by default; these tests mean their contents.
        if (typeof(T).IsArray)
        {
            if (expected is null || actual is null)
            {
                if (expected is not null || actual is not null)
                {
                    throw new PreceptAssertionException($"Expected {Format(expected)} but got {Format(actual)}: {because}");
                }

                return;
            }

            var expectedArray = (Array)(object)expected;
            var actualArray = (Array)(object)actual;

            if (expectedArray.Length != actualArray.Length ||
                !expectedArray.Cast<object?>().SequenceEqual(actualArray.Cast<object?>()))
            {
                throw new PreceptAssertionException($"Expected {Format(expected)} but got {Format(actual)}: {because}");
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
        Array array => $"[{string.Join(", ", array.Cast<object?>().Select(item => item?.ToString() ?? "null"))}]",
        _ => value.ToString() ?? "?",
    };
}
