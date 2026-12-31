using System.Security.Claims;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Moderation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CoopMarket.Api.UnitTests;

public sealed class ModeratorAccessTests
{
    private const string Account = "moderator-account";
    private static readonly Guid Moderator = Guid.NewGuid();
    private string? _actedAs;

    [Fact]
    public async Task Should_Act_WithTheAccount_When_TheModeratorIsNotPartOfIt()
    {
        Assert.IsType<NoContent>(await AskAsync(new Subject(Guid.NewGuid()), Moderator));
        Assert.Equal(Account, _actedAs);
    }

    [Fact]
    public async Task Should_Act_When_TheModeratorHasNoProfile()
    {
        Assert.IsType<NoContent>(await AskAsync(new Subject(Moderator), signedIn: null));
        Assert.Equal(Account, _actedAs);
    }

    [Fact]
    public async Task Should_Refuse_When_TheModeratorIsPartOfIt()
    {
        Assert.IsType<ForbidHttpResult>(await AskAsync(new Subject(Moderator), Moderator));
        Assert.Null(_actedAs);
    }

    [Fact]
    public async Task Should_NotFind_WhatIsNotThere()
    {
        Assert.IsType<NotFound>(await AskAsync(subject: null, Moderator));
        Assert.Null(_actedAs);
    }

    [Fact]
    public async Task Should_ReadNothing_Without_AnAccount()
    {
        IResult result = await new ClaimsPrincipal(new ClaimsIdentity("Test")).AsModeratorAsync<Subject>(
            new Directory(null), () => throw new InvalidOperationException("Nothing may be read."), (_, _) => false,
            (_, _) => throw new InvalidOperationException("Nothing may be done."), CancellationToken.None);

        Assert.IsType<ForbidHttpResult>(result);
    }

    private Task<IResult> AskAsync(Subject? subject, Guid? signedIn) =>
        new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Account)], "Test")).AsModeratorAsync(
            new Directory(signedIn), () => Task.FromResult(subject), (found, memberId) => found.PartyId == memberId,
            (_, accountId) =>
            {
                _actedAs = accountId;
                return Task.FromResult(Results.NoContent());
            },
            CancellationToken.None);

    private sealed record Subject(Guid PartyId);

    private sealed class Directory(Guid? signedIn) : IMemberDirectory
    {
        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult(signedIn is { } id && accountId == Account ? new MemberSummary(id, "Mo", null) : null);

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<Dictionary<Guid, string>> FindNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
