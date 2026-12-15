// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Text.Json;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.Infrastructure;

namespace Duende.IdentityModel;

public class DiscoveryPolicyTests_MtlsEndpointAliases
{
    private const string Authority = "https://authority";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(OidcConstants.Discovery.TokenEndpoint)]
    [InlineData(OidcConstants.Discovery.RevocationEndpoint)]
    [InlineData(OidcConstants.Discovery.IntrospectionEndpoint)]
    [InlineData(OidcConstants.Discovery.DeviceAuthorizationEndpoint)]
    [InlineData(OidcConstants.Discovery.PushedAuthorizationRequestEndpoint)]
    public async Task when_discovery_has_an_http_mtls_alias_under_the_default_policy_expect_a_policy_error_naming_the_alias(string aliasName)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [aliasName] = "http://other.example/connect" });

        disco.IsError.ShouldBeTrue("an http mTLS alias is refused under the default policy, like an http top-level endpoint");
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe($"mTLS endpoint alias {aliasName} does not use HTTPS: http://other.example/connect");
        disco.MtlsEndpointAliases.Json.ShouldBeNull("a refused document must not expose its aliases");
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("/connect/token")]
    [InlineData("ftp://other.example/connect/token")]
    [InlineData("file:///connect/token")]
    [InlineData("")]
    public async Task when_discovery_has_an_mtls_alias_that_is_not_an_absolute_http_or_https_url_expect_a_policy_error_naming_the_alias(string alias)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = alias });

        disco.IsError.ShouldBeTrue("an mTLS alias must be an absolute http or https URL, like a top-level endpoint");
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe($"Malformed mTLS endpoint alias token_endpoint: {alias}");
    }

    [Fact]
    public async Task when_discovery_has_an_mtls_endpoint_alias_that_is_not_a_string_expect_a_policy_error_naming_the_alias()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = 42 });

        disco.IsError.ShouldBeTrue("an mTLS endpoint alias that is not a string is not a URL");
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Malformed mTLS endpoint alias token_endpoint");
    }

    [Theory]
    [InlineData("custom_uri", "http://other.example/custom")]
    [InlineData("scopes_supported", new[] { "openid" })]
    public async Task when_discovery_has_an_mtls_alias_member_that_is_not_an_endpoint_expect_it_to_be_ignored(string name, object value)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.TokenEndpoint] = "https://mtls.other.example/connect/token",
            [name] = value
        });

        disco.IsError.ShouldBeFalse("RFC 8705 section 5 says alias members that don't define an endpoint should be ignored");
        disco.MtlsEndpointAliases.TokenEndpoint.ShouldBe("https://mtls.other.example/connect/token");
    }

    [Fact]
    public async Task when_discovery_has_a_non_endpoint_mtls_alias_member_before_an_http_endpoint_alias_expect_a_policy_error_naming_the_endpoint_alias()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object>
        {
            ["custom_uri"] = "https://other.example/custom",
            [OidcConstants.Discovery.TokenEndpoint] = "http://mtls.other.example/connect/token"
        });

        disco.IsError.ShouldBeTrue("an http endpoint alias after an ignored member is still refused");
        disco.Error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://mtls.other.example/connect/token");
    }

    [Fact]
    public async Task when_discovery_has_an_http_mtls_alias_and_RequireHttps_is_false_expect_the_alias_to_be_accepted()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "http://other.example/connect/token" },
            new DiscoveryPolicy { RequireHttps = false });

        disco.IsError.ShouldBeFalse("RequireHttps = false accepts http mTLS aliases, as it does http top-level endpoints");
        disco.MtlsEndpointAliases.TokenEndpoint.ShouldBe("http://other.example/connect/token");
    }

    [Fact]
    public async Task when_discovery_has_a_malformed_mtls_alias_and_RequireHttps_is_false_expect_a_policy_error_naming_the_alias()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "not a url" },
            new DiscoveryPolicy { RequireHttps = false });

        disco.IsError.ShouldBeTrue("RequireHttps = false does not accept an mTLS alias that is not a URL");
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe("Malformed mTLS endpoint alias token_endpoint: not a url");
    }

    [Theory]
    [InlineData("http://localhost/connect/token")]
    [InlineData("http://127.0.0.1:5000/connect/token")]
    public async Task when_discovery_has_an_http_loopback_mtls_alias_under_the_default_policy_expect_the_alias_to_be_accepted(string alias)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = alias });

        disco.IsError.ShouldBeFalse("the default policy allows http on loopback for mTLS aliases, as it does for top-level endpoints");
        disco.MtlsEndpointAliases.TokenEndpoint.ShouldBe(alias);
    }

    [Fact]
    public async Task when_discovery_has_an_http_loopback_mtls_alias_and_AllowHttpOnLoopback_is_false_expect_a_policy_error_naming_the_alias()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "http://localhost/connect/token" },
            new DiscoveryPolicy { AllowHttpOnLoopback = false });

        disco.IsError.ShouldBeTrue("without AllowHttpOnLoopback an http loopback mTLS alias is refused");
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://localhost/connect/token");
    }

    [Fact]
    public async Task when_discovery_has_an_https_mtls_alias_followed_by_an_http_one_expect_a_policy_error_naming_the_http_alias()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.TokenEndpoint] = "https://mtls.other.example/connect/token",
            [OidcConstants.Discovery.IntrospectionEndpoint] = "http://mtls.other.example/connect/introspect"
        });

        disco.IsError.ShouldBeTrue("every mTLS endpoint alias is checked, not only the first");
        disco.Error.ShouldBe("mTLS endpoint alias introspection_endpoint does not use HTTPS: http://mtls.other.example/connect/introspect");
    }

    [Fact]
    public async Task when_discovery_has_an_http_mtls_alias_and_ValidateEndpoints_is_false_expect_a_policy_error_naming_the_alias()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "http://other.example/connect/token" },
            new DiscoveryPolicy { ValidateEndpoints = false });

        disco.IsError.ShouldBeTrue("ValidateEndpoints = false turns off host checks only, not the HTTPS check");
        disco.Error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://other.example/connect/token");
    }

    [Fact]
    public void when_ValidateEndpoints_is_called_directly_with_an_http_mtls_alias_expect_an_error_naming_the_alias()
    {
        var json = JsonDocument.Parse(CreateDocument(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.TokenEndpoint] = "http://other.example/connect/token"
        })).RootElement;

        var error = new DiscoveryDocumentResponse().ValidateEndpoints(json, new DiscoveryPolicy { Authority = Authority, RequireKeySet = false });

        error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://other.example/connect/token", "the public ValidateEndpoints also checks mTLS aliases");
    }
    private async Task<DiscoveryDocumentResponse> GetDiscoveryDocument(Dictionary<string, object> aliases, DiscoveryPolicy policy = null)
    {
        var document = CreateDocument(aliases);
        var handler = new NetworkHandler(request =>
            request.RequestUri!.AbsoluteUri.EndsWith("jwks") ? File.ReadAllText(FileName.Create("discovery_jwks.json")) : document,
            HttpStatusCode.OK);

        var client = new HttpClient(handler);
        return await client.GetDiscoveryDocumentAsync(new DiscoveryDocumentRequest
        {
            Address = Authority,
            Policy = policy ?? new DiscoveryPolicy()
        }, _ct);
    }

    private static string CreateDocument(Dictionary<string, object> aliases) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.Issuer] = Authority,
            [OidcConstants.Discovery.JwksUri] = $"{Authority}/jwks",
            [OidcConstants.Discovery.TokenEndpoint] = $"{Authority}/connect/token",
            [OidcConstants.Discovery.MtlsEndpointAliases] = aliases
        });
}
