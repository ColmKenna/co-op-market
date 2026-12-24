using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CoopMarket.Modules;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>The website with its real cookies and database, and a stand-in for the sign-in server.</summary>
internal sealed class WebsiteSite : IAsyncDisposable
{
    private readonly WebApplicationFactory<CoopMarketWebEntryPoint> _factory;
    private readonly SessionsReadInterceptor _sessionsReadInterceptor = new();

    public WebsiteSite(string connectionString, Action<IServiceCollection>? configureServices = null)
    {
        _factory = new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Auth:ClientSecret", "secret");
            builder.UseSetting("Accounts:AllowRegistration", "true");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", connectionString);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.AddSingleton<IDbContextOptionsConfiguration<SessionsDbContext>>(
                    new SessionsInterceptorConfiguration(_sessionsReadInterceptor));
                services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                {
                    options.ConfigurationManager =
                        new StaticConfigurationManager<OpenIdConnectConfiguration>(SignInServer.Configuration);
                    options.BackchannelHttpHandler = SignInServer;
                });
                services.AddHttpClient<CoopMarketApiClient>()
                    .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                    .ConfigurePrimaryHttpMessageHandler(() => new StubApi(this));
                configureServices?.Invoke(services);
            });
        });
    }

    /// <summary>Starts at the real time, because tokens are checked against the real clock.</summary>
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public SignInServer SignInServer { get; } = new();

    /// <summary>The API's answer to every call.</summary>
    public HttpStatusCode ApiStatus { get; set; } = HttpStatusCode.ServiceUnavailable;

    public IServiceProvider Services => _factory.Services;

    public int SessionsReadCount => _sessionsReadInterceptor.ReadCount;

    public void ResetSessionsReadCount() => _sessionsReadInterceptor.Reset();

    public WebsiteBrowser OpenBrowser() => new(CreateClient(), SignInServer);

    public async Task<HttpStatusCode> NotifyAsync(string logoutToken)
    {
        using HttpClient client = CreateClient();
        using var form = new FormUrlEncodedContent([new("logout_token", logoutToken)]);
        using HttpResponseMessage response = await client.PostAsync("/signout-backchannel", form);
        return response.StatusCode;
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private HttpClient CreateClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost:7203"),
        AllowAutoRedirect = false,
        HandleCookies = false
    });

    private sealed class StubApi(WebsiteSite site) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(site.ApiStatus));
    }

    private sealed class SessionsInterceptorConfiguration(SessionsReadInterceptor interceptor)
        : IDbContextOptionsConfiguration<SessionsDbContext>
    {
        public void Configure(IServiceProvider serviceProvider, DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.AddInterceptors(interceptor);
    }

    private sealed class SessionsReadInterceptor : DbCommandInterceptor
    {
        private int _readCount;

        public int ReadCount => Volatile.Read(ref _readCount);

        public void Reset() => Interlocked.Exchange(ref _readCount, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            CountIfEndedSessionsRead(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            CountIfEndedSessionsRead(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            CountIfEndedSessionsRead(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            CountIfEndedSessionsRead(command);
            return ValueTask.FromResult(result);
        }

        private void CountIfEndedSessionsRead(DbCommand command)
        {
            string sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("EndedSessions", StringComparison.Ordinal))
                Interlocked.Increment(ref _readCount);
        }
    }
}

/// <summary>Keeps cookies without a clock, so that only the website decides when one is too old.</summary>
internal sealed class WebsiteBrowser(HttpClient client, SignInServer signInServer) : IDisposable
{
    private Dictionary<string, string> _cookies = [];

    /// <summary>When the browser drops the session cookie, or null for when it closes.</summary>
    public DateTimeOffset? CookieExpires { get; private set; }

    /// <summary>Another browser with a copy of the cookies as they are now.</summary>
    public WebsiteBrowser Copy() => new(client, signInServer) { _cookies = new(_cookies) };

    public async Task SignInAsync(string account, string sessionId, bool rememberMe = false) =>
        Assert.Equal("/", (await TrySignInAsync(account, sessionId, rememberMe))?.ToString());

    /// <returns>Where the website sends the browser after the sign-in server's answer.</returns>
    public async Task<Uri?> TrySignInAsync(
        string account, string sessionId, bool rememberMe = false, TimeSpan passwordAge = default,
        string page = "/Account/Login", HttpMethod? method = null)
    {
        using HttpResponseMessage challenge = await SendAsync(new HttpRequestMessage(method ?? HttpMethod.Get, page));
        Assert.True(challenge.Headers.Location is not null, await challenge.Content.ReadAsStringAsync());
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        signInServer.PrepareSignIn(account, sessionId, query["nonce"]!, rememberMe, passwordAge);

        using HttpResponseMessage callback = await SendAsync(new HttpRequestMessage(HttpMethod.Post, "/signin-oidc")
        {
            Content = new FormUrlEncodedContent([new("code", "code"), new("state", query["state"]!)])
        });
        return callback.Headers.Location;
    }

    public Task<HttpResponseMessage> OpenAsync(string page, string destination = "document") =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, page) { Headers = { { "Sec-Fetch-Dest", destination } } });

    public async Task<bool> IsSignedInAsync() => (await GetHomePageAsync()).Contains("Sign out");

    /// <returns>Where the website sends the browser next.</returns>
    public Task<Uri?> SignOutAsync() => SendFormAsync("/Account/Logout");

    /// <summary>Sends a form without fields.</summary>
    /// <returns>Where the website sends the browser next, or null when it stays.</returns>
    public async Task<Uri?> SendFormAsync(string page)
    {
        string html = await GetHomePageAsync();
        string token = System.Text.RegularExpressions.Regex
            .Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        using HttpResponseMessage response = await SendAsync(new HttpRequestMessage(HttpMethod.Post, page)
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)])
        });
        return response.Headers.Location;
    }

    public void Dispose() => client.Dispose();

    private async Task<string> GetHomePageAsync()
    {
        using HttpResponseMessage response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, "/"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        if (_cookies.Count > 0)
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
        HttpResponseMessage response = await client.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values))
            foreach (Microsoft.Net.Http.Headers.SetCookieHeaderValue cookie in
                     Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList(values.ToList()))
            {
                if (cookie.Expires == DateTimeOffset.UnixEpoch)
                    _cookies.Remove(cookie.Name.ToString());
                else
                    _cookies[cookie.Name.ToString()] = cookie.Value.ToString();

                if (cookie.Name.ToString().StartsWith("CoopMarket.Web.Auth", StringComparison.Ordinal))
                    CookieExpires = cookie.Expires;
            }

        return response;
    }
}

/// <summary>Signs tokens as the sign-in server does, and answers the website's calls to it.</summary>
internal sealed class SignInServer : HttpMessageHandler
{
    private const string Issuer = "https://localhost:7201";
    private const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";

    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test" };
    private string _identityToken = "";

    public SignInServer()
    {
        Configuration = new OpenIdConnectConfiguration
        {
            Issuer = Issuer,
            AuthorizationEndpoint = $"{Issuer}/connect/authorize",
            TokenEndpoint = $"{Issuer}/connect/token",
            UserInfoEndpoint = $"{Issuer}/connect/userinfo",
            EndSessionEndpoint = $"{Issuer}/connect/endsession"
        };
        Configuration.SigningKeys.Add(_key);
    }

    public OpenIdConnectConfiguration Configuration { get; }

    public RenewalAnswer Renewal { get; set; } = RenewalAnswer.Accept;

    public int Renewals { get; private set; }

    public void PrepareSignIn(string account, string sessionId, string nonce, bool rememberMe, TimeSpan passwordAge)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = account, ["sid"] = sessionId, ["nonce"] = nonce, ["name"] = account,
            ["auth_time"] = (DateTimeOffset.UtcNow - passwordAge).ToUnixTimeSeconds()
        };
        if (rememberMe)
            claims["remember_me"] = true;
        _identityToken = Sign(claims, "JWT", _key);
    }

    /// <summary>A valid notice, unless a parameter makes it wrong.</summary>
    public string CreateNotice(
        string? account = "alice",
        string? sessionId = null,
        TimeSpan age = default,
        string type = "logout+jwt",
        string audience = "coopmarket-web",
        string issuer = Issuer,
        string logoutEvent = LogoutEvent,
        bool hasNonce = false,
        bool isForged = false)
    {
        var claims = new Dictionary<string, object>
        {
            ["events"] = new Dictionary<string, object> { [logoutEvent] = new Dictionary<string, object>() }
        };
        if (account is not null) claims["sub"] = account;
        if (sessionId is not null) claims["sid"] = sessionId;
        if (hasNonce) claims["nonce"] = "nonce";
        RsaSecurityKey key = isForged ? new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId } : _key;
        return Sign(claims, type, key, audience, issuer, age);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath == "/connect/userinfo")
            return Json(new { sub = new JsonWebToken(_identityToken).Subject });

        string body = await request.Content!.ReadAsStringAsync(cancellationToken);
        if (body.Contains("grant_type=refresh_token"))
        {
            Renewals++;
            if (Renewal == RenewalAnswer.Refuse)
                return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
            if (Renewal == RenewalAnswer.Unreachable)
                throw new HttpRequestException();
        }

        return Json(new
        {
            access_token = "access", refresh_token = "refresh", id_token = _identityToken, token_type = "Bearer", expires_in = 3600
        });
    }

    private static string Sign(
        Dictionary<string, object> claims, string type, SecurityKey key,
        string audience = "coopmarket-web", string issuer = Issuer, TimeSpan age = default)
    {
        DateTime issuedAt = DateTime.UtcNow - age;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            TokenType = type,
            Claims = claims,
            IssuedAt = issuedAt,
            NotBefore = issuedAt,
            Expires = issuedAt.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        });
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), System.Text.Encoding.UTF8, "application/json") };
}

public enum RenewalAnswer
{
    Accept,
    Refuse,
    Unreachable
}
