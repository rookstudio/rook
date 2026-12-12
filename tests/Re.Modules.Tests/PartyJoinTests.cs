using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Product;
using Re.Testing;

namespace Re.Modules.Tests;

public sealed class PartyJoinTests
{
    [Fact]
    public async Task AFailingJoinerDoesNotHideALaterJoiner()
    {
        var registry = new PartyInviteRegistry();
        registry.AddJoiner(new ThrowingJoiner("broken"));
        registry.AddJoiner(new NullJoiner("empty"));
        registry.AddJoiner(new SuccessJoiner("working"));

        var result = await registry.JoinAsync(
            "code", launch: false, instance: null, confirmed: true,
            new Context(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
    }

    private sealed class Context : IExecutionContext
    {
        public PluginId Caller => new("re.modules.tests");
        public Microsoft.Extensions.Logging.ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services => throw new NotSupportedException();
    }

    private sealed class ThrowingJoiner(string sourceId) : IPartyJoinService
    {
        public string SourceId => sourceId;

        public Task<ProductCommandResult> JoinAsync(
            string code, bool launch, string? instance, bool confirmed,
            IExecutionContext context, CancellationToken ct = default) =>
            throw new InvalidOperationException("joiner failed");
    }

    private sealed class NullJoiner(string sourceId) : IPartyJoinService
    {
        public string SourceId => sourceId;

        public Task<ProductCommandResult> JoinAsync(
            string code, bool launch, string? instance, bool confirmed,
            IExecutionContext context, CancellationToken ct = default) =>
            Task.FromResult<ProductCommandResult>(null!);
    }

    private sealed class SuccessJoiner(string sourceId) : IPartyJoinService
    {
        public string SourceId => sourceId;

        public Task<ProductCommandResult> JoinAsync(
            string code, bool launch, string? instance, bool confirmed,
            IExecutionContext context, CancellationToken ct = default) =>
            Task.FromResult(ProductCommandResult.Success("Joined", code));
    }
}
