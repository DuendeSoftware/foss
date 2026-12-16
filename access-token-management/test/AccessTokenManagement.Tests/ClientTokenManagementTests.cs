// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using System.Text.Json;
using Duende.AccessTokenManagement.DPoP;
using Duende.AccessTokenManagement.Framework;
using Duende.IdentityModel;
using Duende.IdentityModel.Client;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RichardSzalay.MockHttp;

namespace Duende.AccessTokenManagement;

public class ClientTokenManagementTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly ServiceCollection _services = [];
    private readonly MockHttpMessageHandler _mockHttp = new();

    public ClientTokenManagementTests()
    {
        _services.AddSingleton<TimeProvider>(The.TimeProvider);
        _mockHttp.Fallback.Respond(req => throw new InvalidOperationException("no handler for " + req.RequestUri));
    }

    private TestData The { get; } = new();
    private TestDataBuilder Some => new(The);

    [Fact]
    public async Task Unknown_client_should_throw_exception()
    {
        _services.AddClientCredentialsTokenManagement();

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var action = async () => await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("unknown"), ct: _ct);

        (await Should.ThrowAsync<OptionsValidationException>(action))
            .Message.ShouldContain("No ClientId configured for client unknown");
    }

    [Fact]
    public async Task Missing_client_id_throw_exception()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client =>
            {
                client.TokenEndpoint = new Uri("https://as/connect/token");
                client.ClientId = null;
                client.ClientSecret = ClientSecret.Parse("notnull");
            });

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var action = async () => await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);

        (await Should.ThrowAsync<OptionsValidationException>(action))
            .Message.ShouldContain("ClientId");
    }


    [Fact]
    public async Task Missing_client_secret_throw_exception()
    {

        _ = _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client =>
            {
                client.TokenEndpoint = new Uri("https://as/connect/token");
                client.ClientId = The.ClientId;
                client.ClientSecret = null;
            });

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());

    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Missing_tokenEndpoint_and_authority_throw_exception(string? authority)
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client =>
            {
                client.TokenEndpoint = null;
                client.Authority = authority;
                client.ClientId = ClientId.Parse("test");
                client.ClientSecret = ClientSecret.Parse("notnull");
            });

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var action = async () => await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);

        var exception = await Should.ThrowAsync<OptionsValidationException>(action);
        exception.Message.ShouldContain("TokenEndpoint");
        exception.Message.ShouldContain("Authority");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokenEndpoint_should_take_precedence_over_authority(bool configureInPostConfigure)
    {
        // Arrange

        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client =>
            {
                client.TokenEndpoint = configureInPostConfigure ? null : The.TokenEndpoint;
                client.Authority = "http://metadata.example";
                client.ClientId = The.ClientId;
                client.ClientSecret = The.ClientSecret;
            });

        if (configureInPostConfigure)
        {
            _services.PostConfigure<ClientCredentialsClient>("test", client => client.TokenEndpoint = The.TokenEndpoint);
        }

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        // Act

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();

        // Assert

        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
    }

    [Theory]
    [InlineData(ClientCredentialStyle.AuthorizationHeader)]
    [InlineData(ClientCredentialStyle.PostBody)]
    public async Task Token_request_and_response_should_have_expected_values(ClientCredentialStyle style)
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client,
                resource: The.Resource,
                style: style,
                parameters: new()
                {
                    ["audience"] = "audience"
                }));

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { "scope", The.Scope.ToString() },
            { "resource", The.Resource.ToString() },
            { "audience", "audience" },
        };

        if (style == ClientCredentialStyle.PostBody)
        {
            expectedRequestFormData.Add("client_id", The.ClientId.ToString());
            expectedRequestFormData.Add("client_secret", The.ClientSecret.ToString());
        }

        if (style == ClientCredentialStyle.PostBody)
        {
            _mockHttp.Expect("/connect/token")
                .WithFormData(expectedRequestFormData)
                .Respond(_ => Some.TokenHttpResponse());
        }
        else if (style == ClientCredentialStyle.AuthorizationHeader)
        {
            _mockHttp.Expect("/connect/token")
                .WithFormData(expectedRequestFormData)
                .WithHeaders("Authorization",
                    "Basic " + BasicAuthenticationOAuthHeaderValue.EncodeCredential(The.ClientId.ToString(), The.ClientSecret.ToString()))
                .Respond(_ => Some.TokenHttpResponse(Some.Token()));
        }

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
    }

    [Fact]
    public async Task Explicit_expires_in_response_should_create_token_with_expiration()
    {

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));

        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .Respond(_ => Some.TokenHttpResponse(Some.Token() with
            {
                expires_in = 300
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken() with
        {
            Expiration = The.CurrentDateTime.Add(TimeSpan.FromSeconds(300))
        });
    }

    [Fact]
    public async Task Missing_expires_in_response_should_create_long_lived_token()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));



        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .Respond(_ => Some.TokenHttpResponse(Some.Token() with
            {
                expires_in = null
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
    }

    [Fact]
    public async Task Request_parameters_should_take_precedence_over_configuration()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client,
                resource: The.Resource,
                parameters: new()
                {
                    ["audience"] = "audience"
                }));
        var request = new TokenRequestParameters
        {
            Scope = Scope.Parse("scope_per_request"),
            Resource = Resource.Parse("resource_per_request"),
            Parameters =
            {
                { "audience", "audience_per_request" },
            },
        };

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { "scope", "scope_per_request" },
            { "resource", "resource_per_request" },
            { "audience", "audience_per_request" },
        };



        _mockHttp.Expect("/connect/token")
            .WithFormData(expectedRequestFormData)
            .Respond(_ => Some.TokenHttpResponse(Some.Token() with
            {
                scope = "scope_per_request"
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), request, _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken() with
        {
            Scope = Scope.Parse("scope_per_request")
        });
    }

    [Fact]
    public async Task Request_assertions_should_be_sent_correctly()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client, resource: The.Resource));

        var request = new TokenRequestParameters
        {
            Assertion = new()
            {
                Type = "type",
                Value = "value"
            }
        };

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { OidcConstants.TokenRequest.ClientAssertionType, "type" },
            { OidcConstants.TokenRequest.ClientAssertion, "value" },
        };



        _mockHttp.Expect("/connect/token")
            .WithFormData(expectedRequestFormData)
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), request, _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
    }

    [Fact]
    public async Task Service_assertions_should_be_sent_correctly()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client, resource: The.Resource));

        _services.AddTransient<IClientAssertionService>(_ =>
            new TestClientAssertionService("test", "service_type", "service_value"));

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { OidcConstants.TokenRequest.ClientAssertionType, "service_type" },
            { OidcConstants.TokenRequest.ClientAssertion, "service_value" },
        };



        _mockHttp.Expect("/connect/token")
            .WithFormData(expectedRequestFormData)
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
    }

    [Fact]
    public async Task Request_assertion_should_take_precedence_over_service_assertion()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client, resource: The.Resource));

        _services.AddTransient<IClientAssertionService>(_ =>
            new TestClientAssertionService("test", "service_type", "service_value"));

        var request = new TokenRequestParameters
        {
            Assertion = new()
            {
                Type = "request_type",
                Value = "request_value"
            }
        };

        var expectedRequestFormData = new Dictionary<string, string>
        {
            { OidcConstants.TokenRequest.ClientAssertionType, "request_type" },
            { OidcConstants.TokenRequest.ClientAssertion, "request_value" },
        };



        _mockHttp.Expect("/connect/token")
            .WithFormData(expectedRequestFormData)
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), request, _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
    }

    [Fact]
    public async Task Service_should_hit_network_only_once_and_then_use_cache()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));



        var mockedRequest = _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());

        // 2nd request
        token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken());
        _mockHttp.GetMatchCount(mockedRequest).ShouldBe(1);
    }

    [Fact]
    public async Task Access_token_exceeding_default_is_accepted_and_served_from_cache_when_MaxAccessTokenLength_is_raised()
    {
        _services.AddClientCredentialsTokenManagement(o => o.MaxAccessTokenLength = AccessToken.MaxLength * 2)
            .AddClient("test", client => Some.ClientCredentialsClient(client));

        var longAccessToken = new string('a', AccessToken.MaxLength + 1);
        var mockedRequest = _mockHttp.When("/connect/token")
            .Respond(_ => Some.TokenHttpResponse(new
            {
                access_token = longAccessToken,
                token_type = "Bearer",
                expires_in = 3600,
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        token.AccessToken.ToString().ShouldBe(longAccessToken);

        token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        token.AccessToken.ToString().ShouldBe(longAccessToken);

        _mockHttp.GetMatchCount(mockedRequest).ShouldBe(1);
    }

    [Fact]
    public async Task When_token_endpoint_scope_exceeds_1024_and_MaxScopeLength_is_raised_then_token_is_cached_and_served_from_cache()
    {
        _services.AddClientCredentialsTokenManagement(o => o.MaxScopeLength = Scope.MaxLength * 2)
            .AddClient("test", client => Some.ClientCredentialsClient(client));

        var longScope = new string('a', Scope.MaxLength + 1);
        var mockedScopeRequest = _mockHttp.When("/connect/token")
            .Respond(_ => Some.TokenHttpResponse(new
            {
                access_token = "access_token",
                token_type = "Bearer",
                expires_in = 3600,
                scope = longScope,
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        token.Scope?.ToString().ShouldBe(longScope);

        token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        token.Scope?.ToString().ShouldBe(longScope);

        _mockHttp.GetMatchCount(mockedScopeRequest).ShouldBe(1);
    }

    [Fact]
    public async Task When_token_endpoint_scope_exceeds_default_MaxScopeLength_then_GetAccessTokenAsync_throws_naming_the_option()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));

        var longScope = new string('a', Scope.MaxLength + 1);
        _mockHttp.When("/connect/token")
            .Respond(_ => Some.TokenHttpResponse(new
            {
                access_token = "access_token",
                token_type = "Bearer",
                expires_in = 3600,
                scope = longScope,
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct));

        exception.Message.ShouldContain("ClientCredentialsTokenManagementOptions.MaxScopeLength");
        exception.Message.ShouldContain(Scope.MaxLength.ToString());
        exception.Message.ShouldNotContain(longScope);
    }

    // HybridCache skips a plain MemoryDistributedCache as its second level, so wrap it.
    private sealed class SharedCache(IDistributedCache inner) : IDistributedCache
    {
        private readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Sets;
        public Task Written => _written.Task;
        public byte[]? Get(string key) => inner.Get(key);
        public Task<byte[]?> GetAsync(string key, CancellationToken ct = default) => inner.GetAsync(key, ct);
        public void Set(string key, byte[] value, DistributedCacheEntryOptions o) { Sets++; inner.Set(key, value, o); _written.TrySetResult(); }
        public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions o, CancellationToken ct = default) { Sets++; await inner.SetAsync(key, value, o, ct); _written.TrySetResult(); }
        public void Refresh(string key) => inner.Refresh(key);
        public Task RefreshAsync(string key, CancellationToken ct = default) => inner.RefreshAsync(key, ct);
        public void Remove(string key) => inner.Remove(key);
        public Task RemoveAsync(string key, CancellationToken ct = default) => inner.RemoveAsync(key, ct);
    }

    private ServiceProvider BuildInstance(SharedCache cache, MockHttpMessageHandler idp, int maxAccessTokenLength)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDistributedCache>(cache);
        services.AddClientCredentialsTokenManagement(o => o.MaxAccessTokenLength = maxAccessTokenLength)
            .AddClient("api", client => Some.ClientCredentialsClient(client));
        services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => idp);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Instance_with_lower_limit_is_served_the_cached_token_written_by_another_instance()
    {
        var cache = new SharedCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));

        var idpA = new MockHttpMessageHandler();
        idpA.When("/connect/token").Respond(_ => Some.TokenHttpResponse(new { access_token = new string('a', 40_000), token_type = "Bearer", expires_in = 3600 }));
        var instanceA = BuildInstance(cache, idpA, maxAccessTokenLength: 65_536);
        await instanceA.GetRequiredService<IClientCredentialsTokenManager>()
            .GetAccessTokenAsync(ClientCredentialsClientName.Parse("api"), ct: _ct).GetToken();
        // HybridCache returns the token before it writes it to the distributed cache, so wait for that write.
        await cache.Written.WaitAsync(TimeSpan.FromSeconds(10), _ct);

        var idpB = new MockHttpMessageHandler();
        var tokenRequestsB = idpB.When("/connect/token").Respond(_ => Some.TokenHttpResponse(new { access_token = new string('b', 100), token_type = "Bearer", expires_in = 3600 }));
        var managerB = BuildInstance(cache, idpB, maxAccessTokenLength: AccessToken.MaxLength).GetRequiredService<IClientCredentialsTokenManager>();

        var lengths = new List<int>();
        for (var call = 1; call <= 3; call++)
        {
            var token = await managerB.GetAccessTokenAsync(ClientCredentialsClientName.Parse("api"), ct: _ct).GetToken();
            lengths.Add(token.AccessToken.ToString().Length);
        }

        new { TokenRequestsByB = idpB.GetMatchCount(tokenRequestsB), Lengths = string.Join(",", lengths) }
            .ShouldBe(new { TokenRequestsByB = 0, Lengths = "40000,40000,40000" });
    }

    [Fact]
    public async Task Token_endpoint_response_over_MaxAccessTokenLength_is_rejected_and_not_cached()
    {
        var cache = new SharedCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        var idp = new MockHttpMessageHandler();
        idp.When("/connect/token").Respond(_ => Some.TokenHttpResponse(new { access_token = new string('a', 40_000), token_type = "Bearer", expires_in = 3600 }));
        var manager = BuildInstance(cache, idp, maxAccessTokenLength: AccessToken.MaxLength).GetRequiredService<IClientCredentialsTokenManager>();

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => manager.GetAccessTokenAsync(ClientCredentialsClientName.Parse("api"), ct: _ct));

        exception.Message.ShouldContain("ClientCredentialsTokenManagementOptions.MaxAccessTokenLength");
        cache.Sets.ShouldBe(0);
    }

    [Fact]
    public async Task Service_should_hit_network_when_cache_throws_exception()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));



        // Get the cache to throw exceptions
        var fakeHybridCache = new FakeHybridCache();
        _services.AddSingleton<HybridCache>(fakeHybridCache);
        fakeHybridCache.OnGetOrCreate = () => throw new InvalidOperationException("Cache error");

        var mockedRequest = _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.GetMatchCount(mockedRequest).ShouldBe(1);
    }

    [Fact]
    public async Task Failed_token_request_should_be_returned_when_cache_throws_exception()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));

        var fakeHybridCache = new FakeHybridCache();
        _services.AddSingleton<HybridCache>(fakeHybridCache);
        fakeHybridCache.OnGetOrCreate = () => throw new InvalidOperationException("Cache error");

        _mockHttp.Expect("/connect/token")
            .Respond(HttpStatusCode.ServiceUnavailable);

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var result = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);

        result.Succeeded.ShouldBeFalse();
        result.FailedResult.ShouldBe(new FailedResult("Service Unavailable", "unknown")
        {
            StatusCode = HttpStatusCode.ServiceUnavailable,
            Kind = TokenFailureKind.ErrorResponse
        });
    }

    [Fact]
    public async Task Service_should_always_hit_network_with_force_renewal()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));



        _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse());
        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.AccessToken.ShouldBe(The.AccessToken);
        token.AccessTokenType.ShouldNotBeNull().ShouldBe(The.TokenType);

        // 2nd request
        _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse());

        token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), new TokenRequestParameters { ForceTokenRenewal = true }, _ct).GetToken();

        token.AccessToken.ShouldBe(The.AccessToken);
        token.AccessTokenType.ShouldNotBeNull().ShouldBe(The.TokenType);

    }

    [Fact]
    public async Task client_with_dpop_key_should_send_proof_token()
    {
        var proof = new TestDPoPProofService { ProofToken = "proof_token" };
        _services.AddSingleton<IDPoPProofService>(proof);

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(
                toConfigure: client,
                jsonWebKey: The.JsonWebKey));



        _mockHttp.Expect("/connect/token")
            .With(m => m.Headers.Any(h => h.Key == "DPoP" && h.Value.FirstOrDefault() == "proof_token"))
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken() with
        {
            DPoPJsonWebKey = The.JsonWebKey
        });
    }

    [Fact]
    public async Task client_should_use_nonce_when_sending_dpop_proof()
    {
        var proof = new TestDPoPProofService { ProofToken = "proof_token", AppendNonce = true };
        _services.AddSingleton<IDPoPProofService>(proof);

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(
                toConfigure: client,
                jsonWebKey: The.JsonWebKey));

        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .With(m => m.Headers.Any(h => h.Key == "DPoP" && h.Value.FirstOrDefault() == "proof_token"))
            .Respond(HttpStatusCode.BadRequest,
                [new KeyValuePair<string, string>("DPoP-Nonce", "some_nonce")],
                "application/json",
                JsonSerializer.Serialize(new { error = "use_dpop_nonce" }));

        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .With(m => m.Headers.Any(h => h.Key == "DPoP" && h.Value.First() == ("proof_tokensome_nonce")))
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken() with
        {
            DPoPJsonWebKey = The.JsonWebKey
        });
    }

    [Theory]
    [MemberData(nameof(TokenEndpointFailures))]
    public async Task Failed_token_request_should_carry_status_kind_and_oauth_error(string behaviour, Func<HttpResponseMessage> respond, FailedResult expected)
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));

        var request = _mockHttp.Expect("/connect/token").Respond(_ => respond());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var result = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);

        result.Succeeded.ShouldBeFalse();
        result.FailedResult.ShouldBe(expected);
        _mockHttp.GetMatchCount(request).ShouldBe(1);
    }

    [Fact]
    public async Task Failed_dpop_nonce_retry_should_carry_status_kind_and_oauth_error()
    {
        var proof = new TestDPoPProofService { ProofToken = "proof_token", AppendNonce = true };
        _services.AddSingleton<IDPoPProofService>(proof);

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(
                toConfigure: client,
                jsonWebKey: The.JsonWebKey));

        var request = _mockHttp.When(The.TokenEndpoint.ToString())
            .Respond(HttpStatusCode.BadRequest,
                [new KeyValuePair<string, string>("DPoP-Nonce", "some_nonce")],
                "application/json",
                JsonSerializer.Serialize(new { error = "use_dpop_nonce" }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var result = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);

        result.Succeeded.ShouldBeFalse();
        result.FailedResult.ShouldBe(new FailedResult("use_dpop_nonce", "unknown")
        {
            StatusCode = HttpStatusCode.BadRequest,
            Kind = TokenFailureKind.ErrorResponse,
            OAuthError = "use_dpop_nonce"
        });
        _mockHttp.GetMatchCount(request).ShouldBe(2);
    }

    [Fact]
    public async Task Cache_auto_tuning_should_persist_across_transient_manager_instances()
    {
        var tokenExpiry = (int)TimeSpan.FromDays(7).TotalSeconds;

        var fakeCache = new FakeHybridCache();
        _services.AddSingleton<HybridCache>(fakeCache);

        _services.AddClientCredentialsTokenManagement(options =>
        {
            options.UseCacheAutoTuning = true;
            options.DefaultCacheLifetime = TimeSpan.FromSeconds(30);
            options.LocalCacheExpiration = TimeSpan.FromMinutes(10);
            options.CacheLifetimeBuffer = 60;
        })
        .AddClient("test", client => Some.ClientCredentialsClient(client));

        _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse(Some.Token() with
            {
                expires_in = tokenExpiry
            }));

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var services = _services.BuildServiceProvider();

        // First request with first manager instance
        var firstManager = services.GetRequiredService<IClientCredentialsTokenManager>();
        var firstToken = await firstManager.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        firstToken.Expiration.ShouldBe(The.CurrentDateTime.Add(TimeSpan.FromSeconds(tokenExpiry)));

        // Get the cache expiration used for the first request
        var firstRequestExpiration = fakeCache.LastOptions?.Expiration;
        // The first request doesn't know the token lifetime yet, so it should use DefaultCacheLifetime (30 seconds)
        firstRequestExpiration.ShouldBe(TimeSpan.FromSeconds(30));

        _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse(Some.Token() with
            {
                expires_in = tokenExpiry
            }));

        var secondManager = services.GetRequiredService<IClientCredentialsTokenManager>();
        var secondToken = await secondManager.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        secondToken.Expiration.ShouldBe(The.CurrentDateTime.Add(TimeSpan.FromSeconds(tokenExpiry)));

        // Get the cache expiration used for the second request
        var secondRequestExpiration = fakeCache.LastOptions?.Expiration;

        // Expect the lifetime to be auto-tuned based on the first token's lifetime minus the buffer
        var expectedExpiration = TimeSpan.FromSeconds(tokenExpiry) - TimeSpan.FromSeconds(60);
        secondRequestExpiration.ShouldBe(expectedExpiration,
            "Second request should use the auto-tuned cache duration learned from the first request");
    }

    [Fact]
    public async Task Per_client_cache_settings_should_override_global_settings()
    {
        var tokenExpiry = (int)TimeSpan.FromDays(7).TotalSeconds;

        var fakeCache = new FakeHybridCache();
        _services.AddSingleton<HybridCache>(fakeCache);

        _services.AddClientCredentialsTokenManagement(options =>
        {
            options.UseCacheAutoTuning = false;
            options.DefaultCacheLifetime = TimeSpan.FromMinutes(5);
            options.CacheLifetimeBuffer = 60;
            options.LocalCacheExpiration = TimeSpan.FromMinutes(1);
        })
        .AddClient("test", client => Some.ClientCredentialsClient(client))
        .ConfigureClientCache("test", options =>
        {
            options.UseCacheAutoTuning = true;
            options.DefaultCacheLifetime = TimeSpan.FromSeconds(30);
            options.CacheLifetimeBuffer = 10;
            options.LocalCacheExpiration = TimeSpan.FromSeconds(20);
        });

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var sut = _services.BuildServiceProvider().GetRequiredService<IClientCredentialsTokenManager>();
        var clientName = ClientCredentialsClientName.Parse("test");

        ExpectTokenRequest(tokenExpiry);
        await sut.GetAccessTokenAsync(clientName, ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        fakeCache.LastOptions!.Expiration.ShouldBe(TimeSpan.FromSeconds(30));
        fakeCache.LastOptions!.LocalCacheExpiration.ShouldBe(TimeSpan.FromSeconds(20));

        ExpectTokenRequest(tokenExpiry);
        await sut.GetAccessTokenAsync(clientName, ct: _ct).GetToken();
        _mockHttp.VerifyNoOutstandingExpectation();

        fakeCache.LastOptions!.Expiration.ShouldBe(TimeSpan.FromSeconds(tokenExpiry) - TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Clients_with_different_cache_settings_should_not_affect_each_other()
    {
        var tokenExpiry = (int)TimeSpan.FromDays(7).TotalSeconds;

        var fakeCache = new FakeHybridCache();
        _services.AddSingleton<HybridCache>(fakeCache);

        _services.AddClientCredentialsTokenManagement(options =>
        {
            options.UseCacheAutoTuning = true;
            options.DefaultCacheLifetime = TimeSpan.FromSeconds(30);
            options.CacheLifetimeBuffer = 60;
        })
        .AddClient("tuned", client => Some.ClientCredentialsClient(client))
        .AddClient("untuned", client => Some.ClientCredentialsClient(client))
        .ConfigureClientCache("untuned", options => options.UseCacheAutoTuning = false);

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var sut = _services.BuildServiceProvider().GetRequiredService<IClientCredentialsTokenManager>();
        var tuned = ClientCredentialsClientName.Parse("tuned");
        var untuned = ClientCredentialsClientName.Parse("untuned");

        async Task<HybridCacheEntryOptions> GetTokenAndCaptureCacheOptions(ClientCredentialsClientName clientName)
        {
            ExpectTokenRequest(tokenExpiry);
            await sut.GetAccessTokenAsync(clientName, ct: _ct).GetToken();
            _mockHttp.VerifyNoOutstandingExpectation();
            return fakeCache.LastOptions!;
        }

        var tunedFirst = await GetTokenAndCaptureCacheOptions(tuned);
        var untunedFirst = await GetTokenAndCaptureCacheOptions(untuned);
        var tunedSecond = await GetTokenAndCaptureCacheOptions(tuned);
        var untunedSecond = await GetTokenAndCaptureCacheOptions(untuned);

        tunedFirst.Expiration.ShouldBe(TimeSpan.FromSeconds(30));
        tunedSecond.Expiration.ShouldBe(TimeSpan.FromSeconds(tokenExpiry) - TimeSpan.FromSeconds(60));
        untunedFirst.Expiration.ShouldBe(TimeSpan.FromSeconds(30));
        untunedSecond.Expiration.ShouldBe(TimeSpan.FromSeconds(30));
        untunedSecond.LocalCacheExpiration.ShouldBe(new ClientCredentialsTokenManagementOptions().LocalCacheExpiration);
    }

    [Fact]
    public async Task Expired_token_check_should_use_per_client_cache_lifetime_buffer()
    {
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client))
            .ConfigureClientCache("test", options => options.CacheLifetimeBuffer = 0);

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        // With the global 60 second buffer, a 10 second token counts as already expired and would be
        // renewed, hitting the throwing fallback handler. A per-client buffer of 0 keeps it valid.
        ExpectTokenRequest(10);

        var sut = _services.BuildServiceProvider().GetRequiredService<IClientCredentialsTokenManager>();
        await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();

        _mockHttp.VerifyNoOutstandingExpectation();
    }

    [Fact]
    public async Task Per_client_cache_settings_should_apply_without_registered_client_options()
    {
        var fakeCache = new FakeHybridCache();
        _services.AddSingleton<HybridCache>(fakeCache);

        var expectedToken = Some.ClientCredentialsToken();
        _services.AddSingleton<IClientCredentialsTokenEndpoint>(new FixedTokenEndpoint(expectedToken));

        _services.AddClientCredentialsTokenManagement()
            .ConfigureClientCache("custom", options => options.DefaultCacheLifetime = TimeSpan.FromSeconds(30));

        var sut = _services.BuildServiceProvider().GetRequiredService<IClientCredentialsTokenManager>();
        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("custom"), ct: _ct).GetToken();

        token.ShouldBe(expectedToken);
        fakeCache.LastOptions!.Expiration.ShouldBe(TimeSpan.FromSeconds(30));
    }

    private void ExpectTokenRequest(int expiresIn) =>
        _mockHttp.Expect("/connect/token")
            .Respond(_ => Some.TokenHttpResponse(Some.Token() with
            {
                expires_in = expiresIn
            }));

    [Fact]
    public async Task dpop_nonce_retry_should_use_fresh_client_assertion()
    {
        var callCount = 0;
        var capturedAssertions = new List<string>();
        _services.AddTransient<IClientAssertionService>(_ =>
            new CountingClientAssertionService("test", () => $"assertion_{Interlocked.Increment(ref callCount)}"));

        var proof = new TestDPoPProofService { ProofToken = "proof_token", AppendNonce = true };
        _services.AddSingleton<IDPoPProofService>(proof);

        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(
                toConfigure: client,
                jsonWebKey: The.JsonWebKey));

        // First request: returns DPoP nonce error
        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .With(m =>
            {
                var content = m.Content!.ReadAsStringAsync().Result;
                var pairs = System.Web.HttpUtility.ParseQueryString(content);
                var assertion = pairs["client_assertion"];
                if (assertion != null)
                {
                    capturedAssertions.Add(assertion);
                }

                return true;
            })
            .Respond(HttpStatusCode.BadRequest,
                [new KeyValuePair<string, string>("DPoP-Nonce", "some_nonce")],
                "application/json",
                JsonSerializer.Serialize(new { error = "use_dpop_nonce" }));

        // Retry request: should succeed
        _mockHttp.Expect(The.TokenEndpoint.ToString())
            .With(m =>
            {
                var content = m.Content!.ReadAsStringAsync().Result;
                var pairs = System.Web.HttpUtility.ParseQueryString(content);
                var assertion = pairs["client_assertion"];
                if (assertion != null)
                {
                    capturedAssertions.Add(assertion);
                }

                return true;
            })
            .Respond(_ => Some.TokenHttpResponse());

        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var token = await sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct).GetToken();

        _mockHttp.VerifyNoOutstandingExpectation();
        token.ShouldBeEquivalentTo(Some.ClientCredentialsToken() with
        {
            DPoPJsonWebKey = The.JsonWebKey
        });

        capturedAssertions.Count.ShouldBe(2, "Expected two token requests (initial + nonce retry)");
        capturedAssertions[0].ShouldNotBe(capturedAssertions[1],
            "Client assertion must be regenerated on DPoP nonce retry, not reused");
    }

    [Fact]
    public async Task Concurrent_callers_sharing_a_failed_token_request_should_get_the_same_failure()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenRequest = _mockHttp.When(The.TokenEndpoint.ToString()).Respond(async _ =>
        {
            started.TrySetResult();
            await gate.Task.WaitAsync(_ct);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var joiningCache = new JoiningHybridCache();
        _services.AddKeyedSingleton<HybridCache>(ServiceProviderKeys.ClientCredentialsTokenCache, joiningCache);
        _services.AddClientCredentialsTokenManagement()
            .AddClient("test", client => Some.ClientCredentialsClient(client));
        _services.AddHttpClient(ClientCredentialsTokenManagementDefaults.BackChannelHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _mockHttp);

        var provider = _services.BuildServiceProvider();
        var sut = provider.GetRequiredService<IClientCredentialsTokenManager>();

        var first = sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);
        await started.Task.WaitAsync(_ct);
        var second = sut.GetAccessTokenAsync(ClientCredentialsClientName.Parse("test"), ct: _ct);
        await joiningCache.SecondCallerJoined.WaitAsync(_ct);
        gate.SetResult();

        var expected = new FailedResult("Service Unavailable", "unknown")
        {
            StatusCode = HttpStatusCode.ServiceUnavailable,
            Kind = TokenFailureKind.ErrorResponse
        };
        (await first).FailedResult.ShouldBe(expected);
        (await second).FailedResult.ShouldBe(expected);
        _mockHttp.GetMatchCount(tokenRequest).ShouldBe(1);
    }

    public static TheoryData<string, Func<HttpResponseMessage>, FailedResult> TokenEndpointFailures => new()
    {
        {
            "connection refused",
            () => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"),
            new FailedResult("Connection refused", "unknown") { Kind = TokenFailureKind.NoResponse }
        },
        {
            "empty 503",
            () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            new FailedResult("Service Unavailable", "unknown")
            {
                StatusCode = HttpStatusCode.ServiceUnavailable,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "empty 599",
            () => new HttpResponseMessage((HttpStatusCode)599),
            new FailedResult("Failed to acquire access token", "unknown")
            {
                StatusCode = (HttpStatusCode)599,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "empty 429",
            () => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            new FailedResult("Too Many Requests", "unknown")
            {
                StatusCode = HttpStatusCode.TooManyRequests,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "401 invalid_client with description",
            () => Response(HttpStatusCode.Unauthorized, "application/json",
                JsonSerializer.Serialize(new { error = "invalid_client", error_description = "bad secret" })),
            new FailedResult("Unauthorized", "bad secret")
            {
                StatusCode = HttpStatusCode.Unauthorized,
                Kind = TokenFailureKind.ErrorResponse,
                OAuthError = "invalid_client"
            }
        },
        {
            "400 invalid_client",
            () => Response(HttpStatusCode.BadRequest, "application/json", JsonSerializer.Serialize(new { error = "invalid_client" })),
            new FailedResult("invalid_client", "unknown")
            {
                StatusCode = HttpStatusCode.BadRequest,
                Kind = TokenFailureKind.ErrorResponse,
                OAuthError = "invalid_client"
            }
        },
        {
            "200 html",
            () => Response(HttpStatusCode.OK, "text/html", "<html>"),
            new FailedResult("'<' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0.", "unknown")
            {
                StatusCode = HttpStatusCode.OK,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "400 json array",
            () => Response(HttpStatusCode.BadRequest, "application/json", "[]"),
            new FailedResult("Token endpoint returned a JSON body that is not an object", "unknown")
            {
                StatusCode = HttpStatusCode.BadRequest,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "400 non-JSON",
            () => Response(HttpStatusCode.BadRequest, "text/plain", "not an oauth error"),
            new FailedResult("'not an oauth error' is an invalid JSON literal. Expected the literal 'null'. LineNumber: 0 | BytePositionInLine: 1.", "unknown")
            {
                StatusCode = HttpStatusCode.BadRequest,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "200 json string",
            () => Response(HttpStatusCode.OK, "application/json", "\"oops\""),
            new FailedResult("Token endpoint returned a JSON body that is not an object", "unknown")
            {
                StatusCode = HttpStatusCode.OK,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "400 numeric error",
            () => Response(HttpStatusCode.BadRequest, "application/json", JsonSerializer.Serialize(new { error = 42 })),
            new FailedResult("42", "unknown")
            {
                StatusCode = HttpStatusCode.BadRequest,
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
            new FailedResult("Found", "unknown")
            {
                StatusCode = HttpStatusCode.Found,
                Kind = TokenFailureKind.ErrorResponse
            }
        },
        {
            "200 with OAuth error",
            () => Response(HttpStatusCode.OK, "application/json",
                JsonSerializer.Serialize(new { error = "invalid_client", error_description = "bad secret" })),
            new FailedResult("invalid_client", "bad secret")
            {
                StatusCode = HttpStatusCode.OK,
                Kind = TokenFailureKind.ErrorResponse,
                OAuthError = "invalid_client"
            }
        },
    };

    private static HttpResponseMessage Response(HttpStatusCode status, string mediaType, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    // A client assertion service that returns a new assertion value on each call,
    // useful for proving that assertions are (or are not) being refreshed.
    private class CountingClientAssertionService(string name, Func<string> valueFactory) : IClientAssertionService
    {
        public Task<ClientAssertion?> GetClientAssertionAsync(
            ClientCredentialsClientName? clientName = null,
            TokenRequestParameters? parameters = null,
            CancellationToken ct = default)
        {
            if (clientName == name)
            {
                return Task.FromResult<ClientAssertion?>(new ClientAssertion
                {
                    Type = OidcConstants.ClientAssertionTypes.JwtBearer,
                    Value = valueFactory()
                });
            }

            return Task.FromResult<ClientAssertion?>(null);
        }
    }

    private sealed class FixedTokenEndpoint(ClientCredentialsToken token) : IClientCredentialsTokenEndpoint
    {
        public Task<TokenResult<ClientCredentialsToken>> RequestAccessTokenAsync(
            ClientCredentialsClientName clientName,
            TokenRequestParameters? parameters = null,
            CancellationToken ct = default) =>
            Task.FromResult<TokenResult<ClientCredentialsToken>>(token);
    }

    private sealed class JoiningHybridCache : HybridCache
    {
        private readonly HybridCache _inner = new ServiceCollection().AddHybridCache().Services
            .BuildServiceProvider().GetRequiredService<HybridCache>();
        private readonly TaskCompletionSource _secondCallerJoined = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public Task SecondCallerJoined => _secondCallerJoined.Task;

        public override ValueTask<T> GetOrCreateAsync<TState, T>(string key, TState state, Func<TState, CancellationToken, ValueTask<T>> factory, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
        {
            var result = _inner.GetOrCreateAsync(key, state, factory, options, tags, cancellationToken);
            if (Interlocked.Increment(ref _calls) == 2)
            {
                _secondCallerJoined.TrySetResult();
            }

            return result;
        }

        public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default) =>
            _inner.SetAsync(key, value, options, tags, cancellationToken);

        public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            _inner.RemoveAsync(key, cancellationToken);

        public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) =>
            _inner.RemoveByTagAsync(tag, cancellationToken);
    }
}
