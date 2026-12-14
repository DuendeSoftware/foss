// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;
using System.Text.Json;
using Duende.IdentityModel.Client;

namespace Duende.IdentityModel.OidcClient;

public class OidcClientRefreshTokenHandlerTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task When_login_access_token_has_expired_then_RefreshTokenHandler_refreshes_before_sending_request()
    {
        var tokenEndpoint = new TokenEndpoint(expiresIn: 1);
        var api = new RecordingApi();
        var client = new OidcClient(new OidcClientOptions
        {
            ClientId = "client",
            Scope = "api offline_access",
            RedirectUri = "https://redirect",
            LoadProfile = false,
            Policy = new Policy { Discovery = new DiscoveryPolicy { RequireKeySet = false } },
            ProviderInformation = new ProviderInformation
            {
                IssuerName = "https://authority",
                AuthorizeEndpoint = "https://authority/authorize",
                TokenEndpoint = "https://authority/token"
            },
            BackchannelHandler = tokenEndpoint,
            RefreshTokenInnerHttpHandler = api
        });
        var state = await client.PrepareLoginAsync(cancellationToken: _ct);
        var login = await client.ProcessResponseAsync($"?state={state.State}&code=code", state, cancellationToken: _ct);
        login.IsError.ShouldBeFalse(login.Error);
        login.AccessToken.ShouldBe("AT-1");

        await Task.Delay(TimeSpan.FromMilliseconds(1200), _ct);
        using var http = new HttpClient(login.RefreshTokenHandler);
        await http.GetAsync("https://api/", _ct);

        api.AccessTokens.ShouldBe(["AT-2"], "the expired login access token must not reach the API");
    }

    private sealed class TokenEndpoint(int expiresIn) : HttpMessageHandler
    {
        private int _issued;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _issued);
            var body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["access_token"] = $"AT-{n}",
                ["token_type"] = "Bearer",
                ["expires_in"] = expiresIn,
                ["refresh_token"] = $"RT-{n}"
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class RecordingApi : HttpMessageHandler
    {
        public List<string> AccessTokens { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            AccessTokens.Add(request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
