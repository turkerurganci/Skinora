using Xunit.Sdk;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>
/// T231 — what a waiting test says when it gives up. The details come from the database, and
/// these tests break its connections: they must not replace the sentence they explain.
/// </summary>
public sealed class JobChainHostMessageTests
{
    private const string Failure = "the job did not run 3 more time(s)";

    [Fact]
    public async Task The_Sentence_Stays_When_Its_Details_Cannot_Be_Read()
    {
        var message = await FailAsync(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("Invalid object name 'Hash'.");
        });

        Assert.Contains(Failure + " within 0 s", message);
        Assert.Contains("ayrıntı okunamadı: InvalidOperationException: Invalid object name 'Hash'.", message);
    }

    [Fact]
    public async Task Details_That_Can_Be_Read_Follow_The_Sentence()
    {
        var message = await FailAsync(() => Task.FromResult("\n  queue: none"));

        Assert.Contains(Failure + " within 0 s\n  queue: none", message);
        Assert.DoesNotContain("okunamadı", message);
    }

    private static async Task<string> FailAsync(Func<Task<string>> details) =>
        (await Assert.ThrowsAsync<FailException>(
            () => JobChainHost.WaitUntilAsync(() => Task.FromResult(false), TimeSpan.Zero, Failure, details))).Message;
}
