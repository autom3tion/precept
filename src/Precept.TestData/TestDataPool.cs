using System.Collections.Concurrent;

namespace Precept;

/// <summary>
/// A set of data items handed out one at a time, so parallel tests never work with the same record.
/// </summary>
/// <remarks>
/// The problem this solves has no configuration answer: some test data cannot be generated and
/// cannot be shared — three pre-provisioned driver accounts on a partner system, a handful of
/// vehicles licensed for a test fleet. A pool turns "we have four of these" into a queue, and a
/// scenario that needs one waits instead of corrupting another scenario's run.
/// </remarks>
internal sealed class TestDataPool
{
    private readonly ConcurrentQueue<object> _free;
    private readonly SemaphoreSlim _available;

    public TestDataPool(string name, Type itemType, IReadOnlyList<object> items)
    {
        Name = name;
        ItemType = itemType;
        Size = items.Count;

        _free = new ConcurrentQueue<object>(items);
        _available = new SemaphoreSlim(items.Count, Math.Max(1, items.Count));
    }

    /// <summary>The data set the pool was filled from.</summary>
    public string Name { get; }

    /// <summary>The type the items were bound to; a second lease of another type is a mistake.</summary>
    public Type ItemType { get; }

    /// <summary>How many items the pool holds in total.</summary>
    public int Size { get; }

    /// <summary>Takes an item, waiting up to <paramref name="timeout"/> for one to come free.</summary>
    /// <exception cref="PreceptInconclusiveException">
    /// Nothing came free in time. That is an environment problem rather than a defect in the code
    /// under test, so it is reported as inconclusive rather than as a failure.
    /// </exception>
    public async Task<object> AcquireAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (Size == 0)
        {
            throw new PreceptInconclusiveException(
                $"The '{Name}' test data pool is empty. Add items to the '{Name}' set in your test data files.");
        }

        if (!await _available.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
        {
            throw new PreceptInconclusiveException(
                $"Waited {timeout.TotalSeconds:0.#}s for an item from the '{Name}' test data pool and all {Size} " +
                "were still leased. Add more items to the set, lower MaxParallelism, or raise " +
                "TestData:LeaseTimeoutMilliseconds in precept.json.");
        }

        // The semaphore count and the queue length move together, so a successful wait always has an
        // item behind it.
        _free.TryDequeue(out var item);
        return item!;
    }

    /// <summary>Returns an item to the pool.</summary>
    public void Release(object item)
    {
        _free.Enqueue(item);
        _available.Release();
    }
}

/// <summary>
/// Exclusive use of one pooled item for the length of a test. Released when the test ends, or
/// earlier if the lease is disposed.
/// </summary>
/// <example>
/// <code>
/// var driver = await TestData.LeaseAsync&lt;TestUser&gt;("drivers");
/// await signIn.SignInAsync(driver.Value.Username, driver.Value.Password);
/// </code>
/// </example>
public sealed class TestDataLease<T> : IAsyncDisposable, IDisposable
{
    private readonly TestDataPool _pool;
    private int _released;

    internal TestDataLease(TestDataPool pool, T value)
    {
        _pool = pool;
        Value = value;
    }

    /// <summary>The leased item. Nothing else in the run holds it until this lease is released.</summary>
    public T Value { get; }

    /// <summary>The pool it came from.</summary>
    public string Pool => _pool.Name;

    /// <summary>
    /// Returns the item to the pool. Called automatically when the test ends, and safe to call
    /// again — releasing early just lets another test have it sooner.
    /// </summary>
    public void Release()
    {
        // The test context releases every lease at the end of the test, so an `await using` that
        // already released must not hand the same item out twice.
        if (Interlocked.Exchange(ref _released, 1) == 0 && Value is not null)
        {
            _pool.Release(Value);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Release();

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Release();
        return ValueTask.CompletedTask;
    }
}
