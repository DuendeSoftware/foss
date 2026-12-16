// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Duende.AccessTokenManagement.Framework;
using Duende.AccessTokenManagement.OpenIdConnect;
using Duende.IdentityModel;
using Duende.IdentityModel.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using RichardSzalay.MockHttp;
using OidcConstants = Duende.IdentityModel.OidcConstants;

namespace Duende.AccessTokenManagement;

public class UserTokenManagementTests(ITestOutputHelper output) : IntegrationTestBase(output)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Anonymous_user_should_return_user_token_error()
    {
        await InitializeAsync();
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_error"), _ct);
        var token = await response.Content.ReadFromJsonAsync<FailedResult>(_ct);

        token.ShouldBe(new FailedResult("No active user") { Kind = TokenFailureKind.NotRequested });
    }

    [Fact]
    public async Task Anonymous_user_should_return_client_token()
    {
        await InitializeAsync();
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/client_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<ClientCredentialsTokenModel>(_ct);

        token!.AccessToken.ShouldNotBeNull();
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("Bearer");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Can_implement_custom_user_principal_transform()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        // Respond to code flow with a short token lifetime so that we trigger refresh on 1st use
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var transformed = false;

        Task<ClaimsPrincipal> LocalTransformPrincipalAsync(ClaimsPrincipal principal, CancellationToken ct)
        {
            transformed = true;
            return Task.FromResult(new ClaimsPrincipal(
                new ClaimsIdentity([
                    new Claim(JwtClaimTypes.Name, "transformed"),
                ], "openid")));
        }

        AppHost.OnConfigureServices += services =>
        {
            services.AddSingleton<TransformPrincipalAfterRefreshAsync>(LocalTransformPrincipalAsync);
        };
        await InitializeAsync();

        await AppHost.LoginAsync("alice");
        // Get a user token. This should trigger a token refresh, which then get's stored and triggers
        // the custom token transform
        await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);

        // Verify that the transform is used.
        transformed.ShouldBeTrue();

        // The transformed principal should now be used.
        var claims = await AppHost.BrowserClient.GetFromJsonAsync<Dictionary<string, string>>(AppHost.Url("/user"), _ct);
        claims![JwtClaimTypes.Name].ShouldBe("transformed");
    }

    [Fact]
    public async Task Standard_initial_token_response_should_return_expected_values()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = "initial_refresh_token",
        };

        // response for re-deeming code
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // 1st request
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("initial_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);

        // 2nd request should not trigger a token request
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("initial_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Missing_expires_in_should_result_in_long_lived_token()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            refresh_token = "initial_refresh_token",
        };

        // response for re-deeming code
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("initial_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token");
        token.Expiration.ShouldBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Missing_initial_refresh_token_response_should_return_access_token()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 3600
        };

        // response for re-deeming code
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("initial_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype");
        token.RefreshToken.ShouldBeNull();
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Missing_initial_refresh_token_and_expired_access_token_should_return_initial_access_token()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10
        };

        // response for re-deeming code
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("initial_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype");
        token.RefreshToken.ShouldBeNull();
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Refresh_succeeds_when_identity_token_exceeds_default_and_MaxIdentityTokenLength_is_raised()
    {
        AppHost.OnConfigureServices += services =>
            services.Configure<UserTokenManagementOptions>(o => o.MaxIdentityTokenLength = IdentityToken.MaxLength * 2);

        var longIdentityToken = new string('a', IdentityToken.MaxLength + 1);
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var refreshTokenResponse = new
        {
            id_token = longIdentityToken,
            access_token = "refreshed_access_token",
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = "refreshed_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "initial_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // first request refreshes (token endpoint response)
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        token.ShouldNotBeNull();
        token.IdentityToken.ShouldBe(longIdentityToken);

        // second request rehydrates the token from the authentication cookie
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        token.ShouldNotBeNull();
        token.IdentityToken.ShouldBe(longIdentityToken);
    }

    [Fact]
    public async Task Login_and_refresh_succeed_when_refresh_token_exceeds_default_and_MaxRefreshTokenLength_is_raised()
    {
        AppHost.OnConfigureServices += services =>
            services.Configure<UserTokenManagementOptions>(o => o.MaxRefreshTokenLength = RefreshToken.MaxLength * 2);

        var loginRefreshToken = new string('a', RefreshToken.MaxLength + 1);
        var refreshedRefreshToken = new string('b', RefreshToken.MaxLength + 1);
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = loginRefreshToken,
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var refreshTokenResponse = new
        {
            id_token = "refreshed_id_token",
            access_token = "refreshed_access_token",
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = refreshedRefreshToken,
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", loginRefreshToken)
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // rehydrates the long login refresh token, then refreshes with it
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("refreshed_access_token");
        token.RefreshToken.ShouldBe(refreshedRefreshToken);
    }

    [Fact]
    public async Task Refresh_succeeds_when_access_token_exceeds_default_and_MaxAccessTokenLength_is_raised()
    {
        AppHost.OnConfigureServices += services =>
            services.Configure<UserTokenManagementOptions>(o => o.MaxAccessTokenLength = AccessToken.MaxLength * 2);

        var longAccessToken = new string('a', AccessToken.MaxLength + 1);
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var refreshTokenResponse = new
        {
            id_token = "refreshed_id_token",
            access_token = longAccessToken,
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = "refreshed_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "initial_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // first request refreshes (token endpoint response)
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe(longAccessToken);

        // second request rehydrates the token from the authentication cookie
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe(longAccessToken);
    }

    [Fact]
    public async Task When_refresh_response_scope_exceeds_1024_and_MaxScopeLength_is_raised_then_new_access_token_is_returned()
    {
        AppHost.OnConfigureServices += services =>
            services.Configure<UserTokenManagementOptions>(o => o.MaxScopeLength = Scope.MaxLength * 2);

        var longScope = new string('a', Scope.MaxLength + 1);
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var refreshTokenResponse = new
        {
            id_token = "refreshed_id_token",
            access_token = "refreshed_access_token",
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = "refreshed_refresh_token",
            scope = longScope,
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "initial_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("refreshed_access_token");
        token.Scope.ShouldBe(longScope);
    }

    [Fact]
    public async Task When_refresh_response_scope_exceeds_default_MaxScopeLength_then_GetUserAccessTokenAsync_throws_naming_the_option()
    {
        var longScope = new string('a', Scope.MaxLength + 1);
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var refreshTokenResponse = new
        {
            id_token = "refreshed_id_token",
            access_token = "refreshed_access_token",
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = "refreshed_refresh_token",
            scope = longScope,
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "initial_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct));

        exception.Message.ShouldContain("UserTokenManagementOptions.MaxScopeLength");
        exception.Message.ShouldContain(Scope.MaxLength.ToString());
        exception.Message.ShouldNotContain(longScope);
    }

    [Fact]
    public async Task Short_token_lifetime_should_trigger_refresh()
    {
        // This test makes an initial token request using code flow and then
        // refreshes the token a couple of times.

        // We mock the expiration of the first few token responses to be short
        // enough that we will automatically refresh immediately when attempting
        // to use the tokens, while the final response gets a long refresh time,
        // allowing us to verify that the token is not refreshed.

        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        // Respond to code flow with a short token lifetime so that we trigger refresh on 1st use
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        // Respond to refresh with a short token lifetime so that we trigger another refresh on 2nd use
        var refreshTokenResponse = new
        {
            id_token = "refreshed1_id_token",
            access_token = "refreshed1_access_token",
            token_type = "tokentype1",
            expires_in = 10,
            refresh_token = "refreshed1_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "initial_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        // Respond to second refresh with a long token lifetime so that we don't trigger another refresh on 3rd use
        var refreshTokenResponse2 = new
        {
            id_token = "refreshed2_id_token",
            access_token = "refreshed2_access_token",
            token_type = "tokentype2",
            expires_in = 3600,
            refresh_token = "refreshed2_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "refreshed1_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse2));

        // setup host
        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // first request should trigger refresh
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.IdentityToken.ShouldNotBeNull().ShouldBe("refreshed1_id_token");
        token.AccessToken.ShouldBe("refreshed1_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype1");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("refreshed1_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);

        // second request should trigger refresh
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.IdentityToken.ShouldNotBeNull().ShouldBe("refreshed2_id_token");
        token.AccessToken.ShouldBe("refreshed2_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype2");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("refreshed2_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);

        // third request should not trigger refresh
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("refreshed2_access_token");
        token.AccessTokenType.ShouldNotBeNull().ShouldBe("tokentype2");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("refreshed2_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Resources_get_distinct_tokens()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        // no resource specified
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "access_token_without_resource",
            token_type = "tokentype",
            expires_in = 3600,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        // resource 1 specified
        var resource1TokenResponse = new
        {
            access_token = "urn:api1_access_token",
            token_type = "tokentype1",
            expires_in = 3600,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("resource", "urn:api1")
            .Respond("application/json", JsonSerializer.Serialize(resource1TokenResponse));

        // resource 2 specified
        var resource2TokenResponse = new
        {
            access_token = "urn:api2_access_token",
            token_type = "tokentype1",
            expires_in = 3600,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("resource", "urn:api2")
            .Respond("application/json", JsonSerializer.Serialize(resource2TokenResponse));

        // setup host
        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // first request - no resource
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("access_token_without_resource");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);

        // second request - with resource api1
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_with_resource/urn:api1"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("urn:api1_access_token");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token"); // This doesn't change with resources!
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);

        // third request - with resource api2
        response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_with_resource/urn:api2"), _ct);
        token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("urn:api2_access_token");
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token");
        token.Expiration.ShouldNotBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task Refresh_responses_without_refresh_token_use_old_refresh_token()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        // short token lifetime should trigger refresh on 1st use
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };

        // response for re-deeming code
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        // note lack of refresh_token
        var refreshTokenResponse = new
        {
            access_token = "refreshed1_access_token",
            token_type = "tokentype1",
            expires_in = 3600,
        };

        // response for refresh
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData("refresh_token", "initial_refresh_token")
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        // setup host
        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // first request should trigger refresh
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.RefreshToken.ShouldNotBeNull().ShouldBe("initial_refresh_token");
    }

    [Fact]
    public async Task Multiple_users_have_distinct_tokens_across_refreshes()
    {
        // setup host
        AppHost.ClientId = "web.short";
        await InitializeAsync();
        await AppHost.LoginAsync("alice");
        var firstResponse = await AppHost.BrowserClient.GetAsync(AppHost.Url("/call_api"), _ct);
        var firstToken = await firstResponse.Content.ReadFromJsonAsync<TokenEchoResponse>(_ct);
        var secondResponse = await AppHost.BrowserClient.GetAsync(AppHost.Url("/call_api"), _ct);
        var secondToken = await secondResponse.Content.ReadFromJsonAsync<TokenEchoResponse>(_ct);
        firstToken.ShouldNotBeNull();
        secondToken.ShouldNotBeNull();
        secondToken.sub.ShouldBe(firstToken.sub);
        secondToken.token.ShouldNotBe(firstToken.token);
        await AppHost.LoginAsync("bob");
        var thirdResponse = await AppHost.BrowserClient.GetAsync(AppHost.Url("/call_api"), _ct);
        var thirdToken = await thirdResponse.Content.ReadFromJsonAsync<TokenEchoResponse>(_ct);
        thirdToken.ShouldNotBeNull();
        thirdToken.sub.ShouldNotBe(secondToken.sub);
        thirdToken.token.ShouldNotBe(firstToken.token);
    }

    [Fact]
    public async Task Logout_should_revoke_refresh_tokens()
    {
        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        var refreshToken = token?.RefreshToken;

        refreshToken.ShouldNotBeNull();

        var introspectionParams = new TokenIntrospectionRequest
        {
            Token = refreshToken,
            TokenTypeHint = OidcConstants.TokenTypes.RefreshToken,
            ClientId = "web",
            ClientSecret = "secret",
            Address = IdentityServerHost.Url("/connect/introspect")
        };

        var introspectionResponse = await IdentityServerHost.HttpClient.IntrospectTokenAsync(introspectionParams, _ct);
        introspectionResponse.ShouldNotBeNull();
        introspectionResponse.IsError.ShouldBeFalse(introspectionResponse.Error);
        introspectionResponse.IsActive.ShouldBeTrue();

        await AppHost.BrowserClient.GetAsync(AppHost.Url("/logout"), _ct);

        var postLogoutIntrospectionResponse =
            await IdentityServerHost.HttpClient.IntrospectTokenAsync(introspectionParams, _ct);
        postLogoutIntrospectionResponse.ShouldNotBeNull();
        postLogoutIntrospectionResponse.IsError.ShouldBeFalse(introspectionResponse.Error);
        postLogoutIntrospectionResponse.IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task Can_request_user_token_using_client_assertions()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;
        AppHost.ClientSecret = null;

        // Use the scheme-derived client name — ConfigureOpenIdConnectOptions calls
        // IClientAssertionService.GetClientAssertionAsync with this name during code exchange.
        var schemeClientName = OpenIdConnectTokenManagementDefaults.ClientCredentialsClientNamePrefix + "oidc";
        AppHost.OnConfigureServices += services =>
        {
            services.AddSingleton<IClientAssertionService>(
                new TestClientAssertionService(schemeClientName, "service_type", "service_value"));
        };

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { OidcConstants.TokenRequest.ClientAssertionType, "service_type" },
            { OidcConstants.TokenRequest.ClientAssertion, "service_value" },
        };
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "clientAssertionsWork",
            expires_in = 3600,
            refresh_token = "initial_refresh_token",
        };

        // response for re-deeming code
        mockHttp.When("/connect/token")
            .WithFormData(expectedRequestFormData)
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));
        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessTokenType.ShouldBe("clientAssertionsWork");
    }

    [Fact]
    public async Task Code_exchange_sends_client_assertion_automatically_when_service_registered()
    {
        // This test verifies that when IClientAssertionService is registered, the assertion
        // is automatically sent during OIDC code exchange WITHOUT any manual PostConfigure workaround.
        // This is the fix for GitHub issue #325
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;
        AppHost.ClientSecret = null;

        // Use the scheme-derived client name that ConfigureOpenIdConnectOptions uses internally
        var schemeClientName = OpenIdConnectTokenManagementDefaults.ClientCredentialsClientNamePrefix + "oidc";
        AppHost.OnConfigureServices += services =>
        {
            services.AddSingleton<IClientAssertionService>(
                new TestClientAssertionService(schemeClientName, "service_type", "auto_assertion_value"));
        };

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { OidcConstants.TokenRequest.ClientAssertionType, "service_type" },
            { OidcConstants.TokenRequest.ClientAssertion, "auto_assertion_value" },
        };
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "assertionAutoSent",
            expires_in = 3600,
            refresh_token = "initial_refresh_token",
        };

        // The code exchange request should include the client assertion automatically
        mockHttp.When("/connect/token")
            .WithFormData(expectedRequestFormData)
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token"), _ct);
        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);

        token.ShouldNotBeNull();
        token.AccessTokenType.ShouldBe("assertionAutoSent");
    }

    [Fact]
    public async Task Refresh_token_request_should_include_additional_parameters()
    {
        /*
         * We attempt to refresh the token as soon as we attempt to retrieve
         * it because the token expires in 10 seconds, which is within the 1 minute RefreshBeforeExpiration window.
         */
        AppHost.ClientId = "web.short";

        AppHost.OnConfigureServices += services =>
        {
            services.PostConfigure<UserTokenManagementOptions>(opt =>
            {
                opt.RefreshBeforeExpiration = TimeSpan.FromMinutes(1);
            });
        };

        AppHost.OnConfigure += app =>
        {
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/refresh_token_with_parameters", async context =>
                {
                    var token = await context.GetUserAccessTokenAsync(new UserTokenRequestParameters
                    {
                        Parameters = new Parameters([
                            new KeyValuePair<string, string>("param_name", "param_value")
                        ])
                    }).GetToken();
                    await context.Response.WriteAsJsonAsync(UserTokenModel.BuildFrom(token));
                });
            });
        };

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/refresh_token_with_parameters"), _ct);
        response.EnsureSuccessStatusCode();

        var refreshTokenRequest = IdentityServerHost.CapturedTokenRequests
            .FirstOrDefault(r => r.TryGetValue("grant_type", out var grantType) && grantType == "refresh_token");

        refreshTokenRequest.ShouldNotBeNull("Expected a refresh token request to be captured");
        refreshTokenRequest.ShouldContainKey("param_name");
        refreshTokenRequest["param_name"].ShouldBe("param_value");
    }

    [Fact]
    public async Task Revoke_refresh_token_request_should_include_additional_parameters()
    {
        AppHost.OnConfigure += app =>
        {
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/revoke_token_with_parameters", async context =>
                {
                    await context.RevokeRefreshTokenAsync(new UserTokenRequestParameters
                    {
                        Parameters = new Parameters([
                            new KeyValuePair<string, string>("param_name", "param_value")
                        ])
                    });
                });
            });
        };

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/revoke_token_with_parameters"), _ct);
        response.EnsureSuccessStatusCode();

        IdentityServerHost.CapturedRevocationRequests.ShouldNotBeEmpty("Expected a revocation request to be captured");
        var revocationRequest = IdentityServerHost.CapturedRevocationRequests.First();
        revocationRequest.ShouldContainKey("param_name");
        revocationRequest["param_name"].ShouldBe("param_value");
    }

    [Fact]
    public async Task Refresh_token_request_should_use_static_assertion_when_provided()
    {
        // When a static Assertion is passed via UserTokenRequestParameters, it should be
        // sent directly on the refresh request instead of calling IClientAssertionService.
        // Covers OpenIdConnectUserTokenEndpoint.RefreshAccessTokenAsync line 67-71.

        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var staticAssertion = new ClientAssertion
        {
            Type = OidcConstants.ClientAssertionTypes.JwtBearer,
            Value = "static_test_assertion_value"
        };

        // Code flow response with a short token lifetime to trigger refresh on first use
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "Bearer",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        // Refresh response — require the static assertion in the form data
        var refreshTokenResponse = new
        {
            access_token = "refreshed_access_token",
            token_type = "Bearer",
            expires_in = 3600,
            refresh_token = "refreshed_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .WithFormData(OidcConstants.TokenRequest.ClientAssertionType, staticAssertion.Type)
            .WithFormData(OidcConstants.TokenRequest.ClientAssertion, staticAssertion.Value)
            .Respond("application/json", JsonSerializer.Serialize(refreshTokenResponse));

        // Add a custom endpoint that passes the static Assertion
        AppHost.OnConfigure += app =>
        {
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/refresh_with_static_assertion", async context =>
                {
                    var token = await context.GetUserAccessTokenAsync(new UserTokenRequestParameters
                    {
                        Assertion = staticAssertion
                    }).GetToken();
                    await context.Response.WriteAsJsonAsync(UserTokenModel.BuildFrom(token));
                });
            });
        };

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        // This triggers a refresh because the initial token has a 10s lifetime
        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/refresh_with_static_assertion"), _ct);
        response.EnsureSuccessStatusCode();

        var token = await response.Content.ReadFromJsonAsync<UserTokenModel>(_ct);
        token.ShouldNotBeNull();
        token.AccessToken.ShouldBe("refreshed_access_token");
    }

    [Theory]
    [MemberData(nameof(RefreshEndpointFailures))]
    public async Task Failed_refresh_request_should_carry_status_kind_and_oauth_error(string behaviour, Func<HttpResponseMessage> respond, FailedResult expected)
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var refreshRequest = mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .Respond(_ => respond());

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_error"), _ct);
        var failure = await response.Content.ReadFromJsonAsync<FailedResult>(_ct);

        failure.ShouldBe(expected);
        mockHttp.GetMatchCount(refreshRequest).ShouldBe(1);
    }

    [Fact]
    public async Task Session_without_tokens_should_fail_as_not_requested()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;
        var tokenRequest = mockHttp.When("/connect/token").Respond(HttpStatusCode.OK);

        await InitializeAsync();
        await AppHost.IssueSessionCookieAsync(new AuthenticationProperties(), new Claim("sub", "alice"));

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_error"), _ct);
        var failure = await response.Content.ReadFromJsonAsync<FailedResult>(_ct);

        failure.ShouldBe(new FailedResult("No tokens in properties") { Kind = TokenFailureKind.NotRequested });
        mockHttp.GetMatchCount(tokenRequest).ShouldBe(0);
    }

    [Fact]
    public async Task Session_with_only_an_id_token_should_fail_as_not_requested()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;
        var tokenRequest = mockHttp.When("/connect/token").Respond(HttpStatusCode.OK);

        await InitializeAsync();
        var props = new AuthenticationProperties();
        props.StoreTokens([new AuthenticationToken { Name = "id_token", Value = "id" }]);
        await AppHost.IssueSessionCookieAsync(props, new Claim("sub", "alice"));

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_error"), _ct);
        var failure = await response.Content.ReadFromJsonAsync<FailedResult>(_ct);

        failure.ShouldBe(new FailedResult("No AccessToken or RefreshToken present in properties") { Kind = TokenFailureKind.NotRequested });
        mockHttp.GetMatchCount(tokenRequest).ShouldBe(0);
    }

    [Fact]
    public async Task Unauthenticatable_sign_in_scheme_should_fail_as_not_requested()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;
        var tokenRequest = mockHttp.When("/connect/token").Respond(HttpStatusCode.OK);

        AppHost.OnConfigureServices += services => services.AddAuthentication().AddCookie("other");
        AppHost.OnConfigure += app => app.UseEndpoints(endpoints =>
            endpoints.MapGet("/other_scheme_token_error", async context =>
            {
                var result = await context.GetUserAccessTokenAsync(new UserTokenRequestParameters
                {
                    SignInScheme = Scheme.Parse("other")
                });
                await context.Response.WriteAsJsonAsync(result.FailedResult);
            }));

        await InitializeAsync();
        await AppHost.IssueSessionCookieAsync(new Claim("sub", "alice"));

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/other_scheme_token_error"), _ct);
        var failure = await response.Content.ReadFromJsonAsync<FailedResult>(_ct);

        failure.ShouldBe(new FailedResult("Cannot authenticate scheme") { Kind = TokenFailureKind.NotRequested });
        mockHttp.GetMatchCount(tokenRequest).ShouldBe(0);
    }

    [Fact]
    public async Task Metadata_not_found_at_refresh_should_throw_with_the_status_on_an_inner_http_request_exception()
    {
        var metadataHttp = new MockHttpMessageHandler();
        metadataHttp.When("*").Respond(HttpStatusCode.NotFound);

        var outer = await GetTokenWithFailingMetadataAsync(metadataHttp);

        outer.ShouldBeOfType<InvalidOperationException>();
        var inner = outer.InnerException.ShouldBeOfType<HttpRequestException>();
        inner.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        outer.Message.ShouldBe($"Unable to load OpenID configuration for configured scheme: {inner.Message}");
        inner.InnerException.ShouldBeNull();
    }

    [Fact]
    public async Task Metadata_connection_refused_at_refresh_should_throw_without_a_status()
    {
        var metadataHttp = new MockHttpMessageHandler();
        metadataHttp.When("*").Throw(new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        var outer = await GetTokenWithFailingMetadataAsync(metadataHttp);

        outer.ShouldBeOfType<InvalidOperationException>();
        var inner = outer.InnerException.ShouldBeOfType<HttpRequestException>();
        inner.StatusCode.ShouldBeNull();
        outer.Message.ShouldBe($"Unable to load OpenID configuration for configured scheme: {inner.Message}");
        inner.InnerException.ShouldBeNull();
    }

    [Fact]
    public async Task Concurrent_refreshes_sharing_a_failed_request_should_get_the_same_failure()
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;

        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCallerJoined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshRequest = mockHttp.When("/connect/token")
            .WithFormData("grant_type", "refresh_token")
            .Respond(async _ =>
            {
                started.TrySetResult();
                await gate.Task.WaitAsync(_ct);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            });

        AppHost.OnConfigureServices += services =>
        {
            var registered = services.Single(d => d.ServiceType == typeof(IUserTokenRequestConcurrencyControl));
            services.Remove(registered);
            services.AddSingleton<IUserTokenRequestConcurrencyControl>(provider =>
                new JoiningConcurrencyControl(
                    (IUserTokenRequestConcurrencyControl)ActivatorUtilities.GetServiceOrCreateInstance(provider, registered.ImplementationType!),
                    secondCallerJoined));
        };

        (TokenResult<UserToken> First, TokenResult<UserToken> Second)? results = null;
        AppHost.OnConfigure += app => app.UseEndpoints(endpoints =>
            endpoints.MapGet("/concurrent_user_tokens", async context =>
            {
                var first = context.GetUserAccessTokenAsync(ct: _ct);
                await started.Task.WaitAsync(_ct);
                var second = context.GetUserAccessTokenAsync(ct: _ct);
                await secondCallerJoined.Task.WaitAsync(_ct);
                gate.SetResult();
                results = (await first, await second);
            }));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/concurrent_user_tokens"), _ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var expected = new FailedResult("Service Unavailable")
        {
            StatusCode = HttpStatusCode.ServiceUnavailable,
            Kind = TokenFailureKind.ErrorResponse
        };
        var (first, second) = results.ShouldNotBeNull();
        first.FailedResult.ShouldBe(expected);
        second.FailedResult.ShouldBe(expected);
        mockHttp.GetMatchCount(refreshRequest).ShouldBe(1);
    }

    public static TheoryData<string, Func<HttpResponseMessage>, FailedResult> RefreshEndpointFailures => new()
    {
        {
            "connection refused",
            () => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"),
            new FailedResult("Connection refused") { Kind = TokenFailureKind.NoResponse }
        },
        {
            "empty 503",
            () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            new FailedResult("Service Unavailable")
            {
                StatusCode = HttpStatusCode.ServiceUnavailable,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "empty 599",
            () => new HttpResponseMessage((HttpStatusCode)599),
            new FailedResult("Failed to acquire access token")
            {
                StatusCode = (HttpStatusCode)599,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "empty 429",
            () => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            new FailedResult("Too Many Requests")
            {
                StatusCode = HttpStatusCode.TooManyRequests,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "401 invalid_grant with description",
            () => Response(HttpStatusCode.Unauthorized, "application/json",
                JsonSerializer.Serialize(new { error = "invalid_grant", error_description = "expired" })),
            new FailedResult("Unauthorized", "expired")
            {
                StatusCode = HttpStatusCode.Unauthorized,
                Kind = TokenFailureKind.ErrorResponse,
                OAuthError = "invalid_grant"
            }
        },
        {
            "400 invalid_grant",
            () => Response(HttpStatusCode.BadRequest, "application/json", JsonSerializer.Serialize(new { error = "invalid_grant" })),
            new FailedResult("invalid_grant")
            {
                StatusCode = HttpStatusCode.BadRequest,
                Kind = TokenFailureKind.ErrorResponse,
                OAuthError = "invalid_grant"
            }
        },
        {
            "200 html",
            () => Response(HttpStatusCode.OK, "text/html", "<html>"),
            new FailedResult("'<' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0.")
            {
                StatusCode = HttpStatusCode.OK,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "400 json array",
            () => Response(HttpStatusCode.BadRequest, "application/json", "[]"),
            new FailedResult("Token endpoint returned a JSON body that is not an object")
            {
                StatusCode = HttpStatusCode.BadRequest,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "400 non-JSON",
            () => Response(HttpStatusCode.BadRequest, "text/plain", "not an oauth error"),
            new FailedResult("'not an oauth error' is an invalid JSON literal. Expected the literal 'null'. LineNumber: 0 | BytePositionInLine: 1.")
            {
                StatusCode = HttpStatusCode.BadRequest,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "200 json string",
            () => Response(HttpStatusCode.OK, "application/json", "\"oops\""),
            new FailedResult("Token endpoint returned a JSON body that is not an object")
            {
                StatusCode = HttpStatusCode.OK,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "302 redirect",
            () =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://elsewhere/token");
                return redirect;
            },
            new FailedResult("Found")
            {
                StatusCode = HttpStatusCode.Found,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "200 with OAuth error",
            () => Response(HttpStatusCode.OK, "application/json",
                JsonSerializer.Serialize(new { error = "invalid_grant", error_description = "expired" })),
            new FailedResult("invalid_grant", "expired")
            {
                StatusCode = HttpStatusCode.OK,
                Kind = TokenFailureKind.ErrorResponse,
                OAuthError = "invalid_grant"
            }
        },
    };

    private static HttpResponseMessage Response(HttpStatusCode status, string mediaType, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private async Task<Exception> GetTokenWithFailingMetadataAsync(MockHttpMessageHandler metadataHttp)
    {
        var mockHttp = new MockHttpMessageHandler();
        AppHost.IdentityServerHttpHandler = mockHttp;
        var initialTokenResponse = new
        {
            id_token = IdentityServerHost.CreateIdToken("1", "web"),
            access_token = "initial_access_token",
            token_type = "tokentype",
            expires_in = 10,
            refresh_token = "initial_refresh_token",
        };
        mockHttp.When("/connect/token")
            .WithFormData("grant_type", "authorization_code")
            .Respond("application/json", JsonSerializer.Serialize(initialTokenResponse));

        var configurationManager = new SwitchableConfigurationManager();
        AppHost.OnConfigureServices += services =>
            services.PostConfigure<OpenIdConnectOptions>("oidc", options =>
            {
                configurationManager.Real = options.ConfigurationManager!;
                configurationManager.CreateFresh = () => new ConfigurationManager<OpenIdConnectConfiguration>(
                    options.MetadataAddress,
                    new OpenIdConnectConfigurationRetriever(),
                    new HttpDocumentRetriever(new HttpClient(metadataHttp)) { RequireHttps = false });
                options.ConfigurationManager = configurationManager;
            });

        Exception? thrown = null;
        AppHost.OnConfigure += app => app.UseEndpoints(endpoints =>
            endpoints.MapGet("/user_token_throws", async context =>
            {
                try
                {
                    await context.GetUserAccessTokenAsync(ct: _ct);
                }
                catch (Exception e)
                {
                    thrown = e;
                }
            }));

        await InitializeAsync();
        await AppHost.LoginAsync("alice");
        configurationManager.FailFreshFetches = true;

        var response = await AppHost.BrowserClient.GetAsync(AppHost.Url("/user_token_throws"), _ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return thrown.ShouldNotBeNull();
    }

    private sealed class SwitchableConfigurationManager : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public IConfigurationManager<OpenIdConnectConfiguration>? Real { get; set; }
        public Func<IConfigurationManager<OpenIdConnectConfiguration>>? CreateFresh { get; set; }
        public bool FailFreshFetches { get; set; }

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) =>
            FailFreshFetches
                ? CreateFresh!().GetConfigurationAsync(cancel)
                : Real!.GetConfigurationAsync(cancel);

        public void RequestRefresh() => Real!.RequestRefresh();
    }

    private sealed class JoiningConcurrencyControl(IUserTokenRequestConcurrencyControl inner, TaskCompletionSource secondCallerJoined)
        : IUserTokenRequestConcurrencyControl
    {
        private int _calls;

        public Task<TokenResult<UserToken>> ExecuteWithConcurrencyControlAsync(UserRefreshToken key, Func<Task<TokenResult<UserToken>>> tokenRetriever, CancellationToken ct = default) =>
            SignalAsync(inner.ExecuteWithConcurrencyControlAsync(key, tokenRetriever, ct));

        public Task<TokenResult<UserToken>> ExecuteWithConcurrencyControlAsync(UserRefreshToken key, UserTokenRequestParameters parameters, Func<Task<TokenResult<UserToken>>> tokenRetriever, CancellationToken ct = default) =>
            SignalAsync(inner.ExecuteWithConcurrencyControlAsync(key, parameters, tokenRetriever, ct));

        private async Task<TokenResult<UserToken>> SignalAsync(Task<TokenResult<UserToken>> joined)
        {
            if (Interlocked.Increment(ref _calls) == 2 && !joined.IsCompleted)
            {
                secondCallerJoined.TrySetResult();
            }

            return await joined;
        }
    }
}
