namespace Precept.Tests;

/// <summary>
/// Covers the assertion engine: how a subject is named, how <c>.Not</c>, <c>.Within</c> and
/// <c>.Because</c> reach an expectation, what a waiting assertion does while it waits, and what a
/// failure ends up saying.
/// </summary>
/// <remarks>
/// Written against <see cref="Check"/> rather than against Precept's own assertions, so a broken
/// assertion engine cannot report itself as green.
/// </remarks>
[TestSuite("Assertions")]
[TestCategory("unit")]
public class AssertionTests
{
    [Test("A satisfied expectation returns quietly")]
    public async Task PassingAssertionIsSilent()
    {
        await Assert.That(2 + 2).ToBeEqualAsync(4);
        await Assert.That("precept").ToContainAsync("cep");
        await Assert.That(new[] { 1, 2, 3 }).ToHaveCountAsync(3);
    }

    [Test("A failure names the expression the test wrote")]
    public async Task FailureNamesTheSubject()
    {
        var total = 41;

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(total).ToBeEqualAsync(42),
            "a failing equality should throw");

        Check.Equal("Expected total to be equal to 42, but found 41.", failure.Message, "the message reads as a sentence");
    }

    [Test("An explicit subject name replaces the expression")]
    public async Task SubjectNameCanBeGiven()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(new[] { "a" }, "the basket").ToHaveCountAsync(2),
            "a failing count should throw");

        Check.Equal(
            "Expected the basket to have 2 items, but found 1: [\"a\"].",
            failure.Message,
            "the given name is used and the collection is rendered");
    }

    [Test("Not inverts the expectation and the message")]
    public async Task NotInverts()
    {
        await Assert.That("precept").Not.ToContainAsync("nunit");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(1).Not.ToBeEqualAsync(1),
            "a negated expectation that holds should fail");

        Check.Contains("not to be equal to 1", failure.Message, "the message negates");
    }

    [Test("Because is appended to the failure")]
    public async Task BecauseIsAppended()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(false, "the flag").Because("the feature is on in staging").ToBeTrueAsync(),
            "a failing assertion should throw");

        Check.Contains("Because the feature is on in staging.", failure.Message, "the reason is carried through");
    }

    [Test("A waiting assertion stops as soon as the value arrives")]
    public async Task EventuallySucceedsWhenTheValueArrives()
    {
        var reads = 0;

        var elapsed = Stopwatch.StartNew();
        await Assert.Eventually(() => ++reads, "the counter")
            .Within(TimeSpan.FromSeconds(5))
            .ToBeGreaterThanOrEqualAsync(3);

        Check.True(reads >= 3, "the provider is read until the expectation holds");
        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), "it returns without burning the whole timeout");
    }

    [Test("A waiting assertion gives up at the deadline and says how long it waited")]
    public async Task EventuallyTimesOut()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.Eventually(() => "pending", "the job status")
                .Within(TimeSpan.FromMilliseconds(200))
                .ToBeEqualAsync("done"),
            "an expectation that never holds should fail");

        Check.Contains("Expected the job status to be equal to \"done\"", failure.Message, "the message names both");
        Check.Contains("after waiting", failure.Message, "and says that it waited");
    }

    [Test("A value that cannot be read yet is retried, and reported if it never can be")]
    public async Task EventuallyRetriesAThrowingProvider()
    {
        var attempts = 0;

        await Assert.Eventually(
                () => attempts++ < 2 ? throw new InvalidOperationException("not ready") : "ready",
                "the service")
            .Within(TimeSpan.FromSeconds(5))
            .ToBeEqualAsync("ready");

        Check.True(attempts > 2, "the provider is retried after it throws");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.Eventually(Down, "the service")
                .Within(TimeSpan.FromMilliseconds(150))
                .ToBeEqualAsync("ready"),
            "a provider that never recovers should fail the assertion");

        Check.Contains("still down", failure.Message, "the last failure to read is reported");
        Check.True(failure.InnerException is InvalidOperationException, "and kept as the cause");
    }

    [Test("A fixed value is evaluated once, however long the timeout")]
    public async Task ValuesAreNotPolled()
    {
        var reads = 0;

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(Read()).Within(TimeSpan.FromSeconds(30)).ToBeEqualAsync(1),
            "a value assertion should fail immediately");

        Check.Equal(1, reads, "the value is read once");
        Check.False(failure.Message.Contains("after waiting", StringComparison.Ordinal), "and nothing is waited for");

        int Read()
        {
            reads++;
            return 0;
        }
    }

    [Test("Multiple collects every failure in the block")]
    public async Task MultipleCollectsFailures()
    {
        var reached = false;

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.MultipleAsync(async () =>
            {
                await Assert.That("Ada", "the name").ToBeEqualAsync("Grace");
                await Assert.That(30, "the age").ToBeGreaterThanAsync(40);
                await Assert.That(true, "the flag").ToBeTrueAsync();
                reached = true;
            }),
            "a block with failures should throw once at the end");

        Check.True(reached, "a failure does not end the block");
        Check.Contains("2 assertions failed:", failure.Message, "both failures are reported");
        Check.Contains("the name", failure.Message, "the first one");
        Check.Contains("the age", failure.Message, "and the second");
    }

    [Test("Multiple is silent when everything holds")]
    public async Task MultiplePassesThrough() =>
        await Assert.MultipleAsync(async () =>
        {
            await Assert.That(1).ToBeEqualAsync(1);
            await Assert.That("a").Not.ToBeEmptyAsync();
        });

    [Test("Multiple reports a block that threw alongside what it collected")]
    public async Task MultipleReportsAThrownException()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.MultipleAsync(async () =>
            {
                await Assert.That(1, "the count").ToBeEqualAsync(2);
                throw new InvalidOperationException("the fixture fell over");
            }),
            "the block should still fail");

        Check.Contains("the count", failure.Message, "what was collected before the exception survives");
        Check.Contains("the fixture fell over", failure.Message, "and the exception is reported with it");
    }

    [Test("Multiple lets a skip out of the block")]
    public async Task MultipleDoesNotSwallowSkips() =>
        await Check.ThrowsAsync<PreceptIgnoreException>(
            () => Assert.MultipleAsync(() => throw new PreceptIgnoreException("nothing to check here")),
            "an outcome exception is not an assertion failure");

    [Test("ToThrowAsync hands the exception back")]
    public async Task ThrowsReturnsTheException()
    {
        var thrown = await Assert.That(() => Withdraw(500)).ToThrowAsync<InvalidOperationException>();

        Check.Contains("no funds", thrown.Message, "the exception is returned for further assertions");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(() => Task.CompletedTask, "the call").ToThrowAsync<InvalidOperationException>(),
            "a call that does not throw should fail the assertion");

        Check.Contains("Expected the call to throw InvalidOperationException, but found nothing thrown.",
            failure.Message, "the message says what was expected");
    }

    [Test("ToCompleteAsync fails with the exception that escaped")]
    public async Task CompleteReportsTheException()
    {
        await Assert.That(() => Task.CompletedTask).ToCompleteAsync();

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(() => CallGatewayAsync(), "the call").ToCompleteAsync(),
            "a call that throws should fail the assertion");

        Check.Contains("TimeoutException: gateway", failure.Message, "the exception is named");
    }

    [Test("ToPassAsync runs the block again until it passes")]
    public async Task PassRetriesTheBlock()
    {
        var attempts = 0;

        await Assert.That(async () =>
            {
                attempts++;
                await Assert.That(attempts, "the first check").ToBeGreaterThanOrEqualAsync(2);
                await Assert.That(attempts, "the second check").ToBeGreaterThanOrEqualAsync(3);
            })
            .Within(TimeSpan.FromSeconds(5))
            .ToPassAsync();

        Check.Equal(3, attempts, "it stops at the first attempt that passes");
    }

    [Test("ToPassAsync gives up at the deadline with the last attempt's failure")]
    public async Task PassTimesOut()
    {
        var attempts = 0;

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(async () => await Assert.That(++attempts, "the count").ToBeEqualAsync(-1), "the order")
                .Within(TimeSpan.FromMilliseconds(250))
                .Because("it ships within the hour")
                .ToPassAsync(),
            "a block that never passes should fail");

        Check.True(attempts > 1, "it was tried again");
        Check.Contains($"Expected the order to pass, but found it still failing after {attempts} attempts in 0.", failure.Message, "how long it was tried");
        Check.Contains("Because it ships within the hour.", failure.Message, "the reason");
        Check.Contains($"Expected the count to be equal to -1, but found {attempts}.", failure.Message, "and the last failure");
    }

    [Test("ToPassAsync retries a block that throws, a timed-out request included")]
    public async Task PassRetriesExceptions()
    {
        var attempts = 0;

        await Assert.That(() => ++attempts switch
            {
                1 => throw new InvalidOperationException("not ready"),
                // What HttpClient throws for a timeout. The test itself has not been cancelled.
                2 => throw new TaskCanceledException("the request timed out"),
                _ => Task.CompletedTask,
            })
            .Within(TimeSpan.FromSeconds(5))
            .ToPassAsync();

        Check.Equal(3, attempts, "attempts");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(() => CallGatewayAsync(), "the call").Within(TimeSpan.Zero).ToPassAsync(),
            "a block that always throws should fail");

        Check.Contains("after 1 attempt in", failure.Message, "no time to wait is still one attempt");
        Check.Contains("TimeoutException: gateway", failure.Message, "the exception is named");
    }

    [Test("ToPassAsync retries inside Multiple, which collects only the final failure")]
    public async Task PassInsideMultiple()
    {
        var attempts = 0;

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.MultipleAsync(async () =>
            {
                await Assert.That(async () => await Assert.That(++attempts).ToBeEqualAsync(3))
                    .Within(TimeSpan.FromSeconds(5))
                    .ToPassAsync();
                await Assert.That(async () => await Assert.That(1, "the inner").ToBeEqualAsync(2), "the block")
                    .Within(TimeSpan.FromMilliseconds(150))
                    .ToPassAsync();
                await Assert.That("a", "the last").ToBeEqualAsync("b");
            }),
            "what never passed should fail the block");

        Check.Equal(3, attempts, "a failed attempt is retried rather than collected");
        Check.Contains("2 assertions failed:", failure.Message, "one failure for the block, and the one after it");
        Check.Contains("Expected the last to be equal to", failure.Message, "collecting goes on afterwards");
    }

    [Test("Multiple inside ToPassAsync is one attempt")]
    public async Task MultipleInsidePass()
    {
        var attempts = 0;

        await Assert.That(() => Assert.MultipleAsync(async () =>
            {
                attempts++;
                await Assert.That(attempts).ToBeGreaterThanOrEqualAsync(2);
                await Assert.That(attempts).ToBeGreaterThanOrEqualAsync(3);
            }))
            .Within(TimeSpan.FromSeconds(5))
            .ToPassAsync();

        Check.Equal(3, attempts, "attempts");
    }

    [Test("ToPassAsync lets a skip out at once")]
    public async Task PassLetsASkipOut()
    {
        var attempts = 0;

        await Check.ThrowsAsync<PreceptIgnoreException>(
            () => Assert.That(() =>
                {
                    attempts++;
                    throw new PreceptIgnoreException("not here");
                })
                .Within(TimeSpan.FromSeconds(5))
                .ToPassAsync(),
            "a skip is a verdict, not a failed attempt");

        Check.Equal(1, attempts, "attempts");
    }

    [Test("A block of several lines is not quoted in the failure")]
    public async Task PassNamesALongBlock()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("no");
            }).Within(TimeSpan.Zero).ToPassAsync(),
            "the block always throws");

        Check.Contains("Expected the block to pass, but found it still failing", failure.Message, "the message");
    }

    [Test("Eventually retries a timed-out request")]
    public async Task EventuallyRetriesATimeout()
    {
        var attempts = 0;

        // What HttpClient throws for a timeout. The test itself has not been cancelled.
        await Assert.Eventually(() => ++attempts == 1 ? throw new TaskCanceledException("the request timed out") : attempts, "the job")
            .Within(TimeSpan.FromSeconds(5))
            .ToBeEqualAsync(2);

        Check.Equal(2, attempts, "attempts");
    }

    [Test("Eventually stops when the test is cancelled")]
    public async Task EventuallyStopsWithTheTest()
    {
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;
        var test = new PreceptTestContext("test-1", "A test", "Precept.Tests.AssertionTests", "Scenario", [],
            new ServiceCollection().BuildServiceProvider(), cancellation.Token);

        using (PreceptTestContext.Enter(test))
        {
            await Check.ThrowsAsync<OperationCanceledException>(
                () => Assert.Eventually(Read, "the job").Within(TimeSpan.FromSeconds(5)).ToBeEqualAsync(2),
                "the test's own cancellation is not a value that has yet to arrive");
        }

        Check.Equal(1, attempts, "attempts");

        int Read()
        {
            attempts++;
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        }
    }

    [Test("ToPassAsync stops when the test is cancelled")]
    public async Task PassStopsWithTheTest()
    {
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;
        var test = new PreceptTestContext("test-1", "A test", "Precept.Tests.AssertionTests", "Scenario", [],
            new ServiceCollection().BuildServiceProvider(), cancellation.Token);

        using (PreceptTestContext.Enter(test))
        {
            await Check.ThrowsAsync<OperationCanceledException>(
                () => Assert.That(() =>
                    {
                        attempts++;
                        cancellation.Cancel();
                        return Task.FromCanceled(cancellation.Token);
                    })
                    .Within(TimeSpan.FromSeconds(5))
                    .ToPassAsync(),
                "the test's own cancellation is not a failed attempt");
        }

        Check.Equal(1, attempts, "attempts");
    }

    [Test("Not.ToPassAsync is refused")]
    public async Task PassCannotBeNegated()
    {
        var error = await Check.ThrowsAsync<InvalidOperationException>(
            () => Assert.That(() => Task.CompletedTask).Not.ToPassAsync(),
            "it could mean two things");

        Check.Contains("ToPassAsync", error.Message, "the message names it");
    }

    [Test("Map narrows the subject and its name")]
    public async Task MapNarrowsTheSubject()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(new Order(7), "the order").Map(order => order.Lines, "line count").ToBeEqualAsync(3),
            "an assertion on a mapped value should fail");

        Check.Equal("Expected the order line count to be equal to 3, but found 7.", failure.Message,
            "the names compose");
    }

    [Test("Map keeps the waiting")]
    public async Task MapKeepsPolling()
    {
        var lines = 0;

        await Assert.Eventually(() => new Order(++lines), "the order")
            .Within(TimeSpan.FromSeconds(5))
            .Map(order => order.Lines, "line count")
            .ToBeGreaterThanOrEqualAsync(3);

        Check.True(lines >= 3, "the mapped subject is re-read too");
    }

    [Test("An expectation of your own reads like the built-in ones")]
    public async Task CustomExpectationsComposeWithTheEngine()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(new Order(0), "the order").ToBeShippableAsync(),
            "a custom assertion should fail like any other");

        Check.Equal("Expected the order to be shippable, but found an order with 0 lines.", failure.Message,
            "the engine builds the sentence around the expectation");

        await Assert.That(new Order(2)).ToBeShippableAsync();
        await Assert.That(new Order(0)).Not.ToBeShippableAsync();
    }

    [Test("An expectation of your own can be collected like any other")]
    public async Task CustomExpectationsAreCollected()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.MultipleAsync(async () =>
            {
                await Assert.That(new Order(0), "the first order").ToBeShippableAsync();
                await Assert.That(new Order(0), "the second order").ToBeShippableAsync();
            }),
            "custom assertions go through the same engine");

        Check.Contains("2 assertions failed:", failure.Message, "so a block collects them too");
    }

    [Test("Values are rendered the way a reader expects")]
    public void ValuesAreRendered()
    {
        Check.Equal("null", AssertionValue.Describe(null), "null");
        Check.Equal("\"text\"", AssertionValue.Describe("text"), "strings are quoted");
        Check.Equal("true", AssertionValue.Describe(true), "booleans are lower case");
        Check.Equal("[1, 2, 3]", AssertionValue.Describe(new[] { 1, 2, 3 }), "collections are bracketed");
        Check.Equal("[\"a\", \"b\"]", AssertionValue.Describe(new List<string> { "a", "b" }), "and their items described");
        Check.Contains("…", AssertionValue.Describe(Enumerable.Range(0, 50)), "long collections are cut short");
    }

    private static string Down() => throw new InvalidOperationException("still down");

    private static void Withdraw(decimal amount) =>
        throw new InvalidOperationException($"no funds for {amount}");

    private static Task CallGatewayAsync() => Task.FromException(new TimeoutException("gateway"));
}

/// <summary>An order, as the subject of the assertion below.</summary>
internal sealed record Order(int Lines);

/// <summary>
/// An assertion written the way a test project or a module would write one: an extension method on
/// <see cref="Subject{T}"/> that hands an <see cref="Expectation{T}"/> to the engine.
/// </summary>
internal static class OrderAssertions
{
    public static Task ToBeShippableAsync(this Subject<Order> subject) =>
        subject.ExpectAsync(Expectation.For<Order>(
            "be shippable",
            order => order.Lines > 0,
            order => $"an order with {order.Lines} lines"));
}
