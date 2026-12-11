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
    public async Task When_an_alias_uses_http_with_the_default_policy_then_a_policy_error_names_the_alias(string aliasName)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [aliasName] = "http://other.example/connect" });

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe($"mTLS endpoint alias {aliasName} does not use HTTPS: http://other.example/connect");
        disco.MtlsEndpointAliases.Json.ShouldBeNull();
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("/connect/token")]
    [InlineData("ftp://other.example/connect/token")]
    [InlineData("file:///connect/token")]
    [InlineData("")]
    public async Task When_an_alias_is_not_an_absolute_http_url_then_a_policy_error_names_the_alias(string alias)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = alias });

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe($"Malformed mTLS endpoint alias token_endpoint: {alias}");
    }

    [Fact]
    public async Task When_an_alias_is_not_a_string_then_a_policy_error_names_the_alias()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = 42 });

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Malformed mTLS endpoint alias token_endpoint");
    }

    [Fact]
    public async Task When_an_alias_with_a_name_not_ending_in_endpoint_uses_http_then_a_policy_error_names_the_alias()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { ["custom_uri"] = "http://other.example/custom" });

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe("mTLS endpoint alias custom_uri does not use HTTPS: http://other.example/custom");
    }

    [Fact]
    public async Task When_an_https_alias_is_on_another_host_with_the_default_policy_then_it_is_accepted()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.TokenEndpoint] = "https://mtls.other.example/connect/token"
        });

        disco.IsError.ShouldBeFalse();
        disco.MtlsEndpointAliases.TokenEndpoint.ShouldBe("https://mtls.other.example/connect/token");
    }

    [Fact]
    public async Task When_RequireHttps_is_false_then_an_http_alias_is_accepted()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "http://other.example/connect/token" },
            new DiscoveryPolicy { RequireHttps = false });

        disco.IsError.ShouldBeFalse();
        disco.MtlsEndpointAliases.TokenEndpoint.ShouldBe("http://other.example/connect/token");
    }

    [Fact]
    public async Task When_RequireHttps_is_false_then_a_malformed_alias_is_still_rejected()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "not a url" },
            new DiscoveryPolicy { RequireHttps = false });

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe("Malformed mTLS endpoint alias token_endpoint: not a url");
    }

    [Theory]
    [InlineData("http://localhost/connect/token")]
    [InlineData("http://127.0.0.1:5000/connect/token")]
    public async Task When_AllowHttpOnLoopback_is_true_then_an_http_loopback_alias_is_accepted(string alias)
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = alias });

        disco.IsError.ShouldBeFalse();
        disco.MtlsEndpointAliases.TokenEndpoint.ShouldBe(alias);
    }

    [Fact]
    public async Task When_AllowHttpOnLoopback_is_false_then_an_http_loopback_alias_is_rejected()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "http://localhost/connect/token" },
            new DiscoveryPolicy { AllowHttpOnLoopback = false });

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://localhost/connect/token");
    }

    [Fact]
    public async Task When_the_second_alias_uses_http_then_a_policy_error_names_that_alias()
    {
        var disco = await GetDiscoveryDocument(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.TokenEndpoint] = "https://mtls.other.example/connect/token",
            [OidcConstants.Discovery.IntrospectionEndpoint] = "http://mtls.other.example/connect/introspect"
        });

        disco.IsError.ShouldBeTrue();
        disco.Error.ShouldBe("mTLS endpoint alias introspection_endpoint does not use HTTPS: http://mtls.other.example/connect/introspect");
    }

    [Fact]
    public async Task When_ValidateEndpoints_is_false_then_an_http_alias_is_still_rejected()
    {
        var disco = await GetDiscoveryDocument(
            new Dictionary<string, object> { [OidcConstants.Discovery.TokenEndpoint] = "http://other.example/connect/token" },
            new DiscoveryPolicy { ValidateEndpoints = false });

        disco.IsError.ShouldBeTrue();
        disco.Error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://other.example/connect/token");
    }

    [Fact]
    public void When_ValidateEndpoints_is_called_directly_then_http_aliases_are_rejected()
    {
        var json = JsonDocument.Parse(CreateDocument(new Dictionary<string, object>
        {
            [OidcConstants.Discovery.TokenEndpoint] = "http://other.example/connect/token"
        })).RootElement;

        var error = new DiscoveryDocumentResponse().ValidateEndpoints(json, new DiscoveryPolicy { Authority = Authority });

        error.ShouldBe("mTLS endpoint alias token_endpoint does not use HTTPS: http://other.example/connect/token");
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
