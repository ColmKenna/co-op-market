using CoopMarket.Pages.Admin.Clients;
using CoopMarket.Services.Clients;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace CoopMarket.Admin.UnitTests.Clients;

public class TokenSettingsPageTests
{
    [Fact]
    public async Task Should_RejectBothHandlersBeforeAccessingStore_When_MissingId()
    {
        var service = new Mock<IClientTokenSettingsService>(MockBehavior.Strict);
        var page = new TokenSettingsModel(service.Object);
        Assert.IsType<NotFoundResult>(await page.OnGetAsync(default));
        Assert.IsType<NotFoundResult>(await page.OnPostAsync(default));
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_InvalidFormWithClientRemovedBeforeReload()
    {
        var service = new Mock<IClientTokenSettingsService>();
        var page = new TokenSettingsModel(service.Object) { Id = "missing" };
        page.ModelState.AddModelError("Input.RefreshTokenUsage", "Invalid usage");
        Assert.IsType<NotFoundResult>(await page.OnPostAsync(default));
        service.Verify(s => s.GetClientTokenSettingsAsync(ClientId.Create("missing"), default), Times.Once);
    }

    [Fact]
    public async Task Should_NotSwitchAwayFromLifetimeError_When_ValidConsentFields()
    {
        var service = new Mock<IClientTokenSettingsService>();
        service.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("client"), default))
            .ReturnsAsync(new ClientTokenSettingsModel { ClientId = ClientId.Create("client"), ClientName = "Client" });
        var page = new TokenSettingsModel(service.Object) { Id = "client" };
        page.ModelState.SetModelValue("Input.AllowOfflineAccess", "true", "true");
        page.ModelState.AddModelError("Input.AccessTokenLifetime", "Invalid lifetime");
        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal(0, page.ActiveTabIndex);
    }

    [Theory]
    [InlineData("Input.RequireConsent")]
    [InlineData("Input.AllowOfflineAccess")]
    [InlineData("Input.RefreshTokenUsage")]
    [InlineData("Input.RefreshTokenExpiration")]
    [InlineData("Input.AbsoluteRefreshTokenLifetime")]
    [InlineData("Input.SlidingRefreshTokenLifetime")]
    public async Task Should_SelectConsentTab_When_InvalidModelStateOnTab1Field(string fieldKey)
    {
        var service = new Mock<IClientTokenSettingsService>();
        service.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("client"), default))
            .ReturnsAsync(new ClientTokenSettingsModel { ClientId = ClientId.Create("client"), ClientName = "Client" });
        var page = new TokenSettingsModel(service.Object) { Id = "client" };
        page.ModelState.AddModelError(fieldKey, "Invalid value");

        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal(1, page.ActiveTabIndex);
    }

    [Theory]
    [InlineData("Input.AbsoluteRefreshTokenLifetime")]
    [InlineData("Input.SlidingRefreshTokenLifetime")]
    public async Task Should_SelectConsentTab_When_ServiceValidationFailsOnRefreshTokenLifetime(string fieldKey)
    {
        var service = new Mock<IClientTokenSettingsService>();
        service.Setup(s => s.UpdateClientTokenSettingsAsync(ClientId.Create("client"),
                It.IsAny<ClientTokenSettingsInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CoopMarket.Services.Validation.AdminMutationResult.ValidationFailure(
                fieldKey, "Out of range."));
        service.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("client"), default))
            .ReturnsAsync(new ClientTokenSettingsModel { ClientId = ClientId.Create("client"), ClientName = "Client" });
        var page = new TokenSettingsModel(service.Object)
        {
            Id = "client",
            Input = new TokenSettingsInputModel
            {
                AccessTokenLifetime = 3600,
                IdentityTokenLifetime = 300
            }
        };

        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal(1, page.ActiveTabIndex);
    }

    [Fact]
    public async Task Should_RestorePersistedRefreshTokenSettings_When_InvalidPostWithOfflineAccessDisabled()
    {
        var service = new Mock<IClientTokenSettingsService>();
        service.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("client"), default))
            .ReturnsAsync(new ClientTokenSettingsModel
            {
                ClientId = ClientId.Create("client"),
                ClientName = "Client",
                AllowOfflineAccess = true,
                RefreshToken = new RefreshTokenSettings
                {
                    Usage = Duende.IdentityServer.Models.TokenUsage.OneTimeOnly,
                    Expiration = Duende.IdentityServer.Models.TokenExpiration.Absolute,
                    AbsoluteLifetime = TokenLifetime.FromSeconds(2592000),
                    SlidingLifetime = TokenLifetime.FromSeconds(1296000)
                }
            });

        var page = new TokenSettingsModel(service.Object)
        {
            Id = "client",
            Input = new TokenSettingsInputModel
            {
                AccessTokenLifetime = 10,
                IdentityTokenLifetime = 300,
                AllowOfflineAccess = false,
                RefreshTokenUsage = 0,
                RefreshTokenExpiration = 0,
                AbsoluteRefreshTokenLifetime = 0,
                SlidingRefreshTokenLifetime = 0
            }
        };
        page.ModelState.AddModelError("Input.AccessTokenLifetime", "Out of range.");

        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal((int)Duende.IdentityServer.Models.TokenUsage.OneTimeOnly, page.Input.RefreshTokenUsage);
        Assert.Equal((int)Duende.IdentityServer.Models.TokenExpiration.Absolute, page.Input.RefreshTokenExpiration);
        Assert.Equal(2592000, page.Input.AbsoluteRefreshTokenLifetime);
        Assert.Equal(1296000, page.Input.SlidingRefreshTokenLifetime);
    }

    [Fact]
    public async Task Should_PreservePostedRefreshTokenSettings_When_InvalidPostWithOfflineAccessEnabled()
    {
        var service = new Mock<IClientTokenSettingsService>();
        service.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("client"), default))
            .ReturnsAsync(new ClientTokenSettingsModel
            {
                ClientId = ClientId.Create("client"),
                ClientName = "Client",
                AllowOfflineAccess = true,
                RefreshToken = new RefreshTokenSettings
                {
                    Usage = Duende.IdentityServer.Models.TokenUsage.OneTimeOnly,
                    Expiration = Duende.IdentityServer.Models.TokenExpiration.Absolute,
                    AbsoluteLifetime = TokenLifetime.FromSeconds(2592000),
                    SlidingLifetime = TokenLifetime.FromSeconds(1296000)
                }
            });

        var page = new TokenSettingsModel(service.Object)
        {
            Id = "client",
            Input = new TokenSettingsInputModel
            {
                AccessTokenLifetime = 10,
                IdentityTokenLifetime = 300,
                AllowOfflineAccess = true,
                RefreshTokenUsage = (int)Duende.IdentityServer.Models.TokenUsage.ReUse,
                RefreshTokenExpiration = (int)Duende.IdentityServer.Models.TokenExpiration.Sliding,
                AbsoluteRefreshTokenLifetime = 86400,
                SlidingRefreshTokenLifetime = 43200
            }
        };
        page.ModelState.AddModelError("Input.AccessTokenLifetime", "Out of range.");

        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal((int)Duende.IdentityServer.Models.TokenUsage.ReUse, page.Input.RefreshTokenUsage);
        Assert.Equal((int)Duende.IdentityServer.Models.TokenExpiration.Sliding, page.Input.RefreshTokenExpiration);
        Assert.Equal(86400, page.Input.AbsoluteRefreshTokenLifetime);
        Assert.Equal(43200, page.Input.SlidingRefreshTokenLifetime);
    }
}
