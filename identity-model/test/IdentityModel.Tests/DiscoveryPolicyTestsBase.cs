// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Duende.IdentityModel.Client;
using Duende.IdentityModel.Infrastructure;

namespace Duende.IdentityModel;

public abstract class DiscoveryPolicyTestsBase
{
    private readonly IAuthorityValidationStrategy _authorityValidationStrategy;

    protected DiscoveryPolicyTestsBase(IAuthorityValidationStrategy authorityValidationStrategy) =>
        _authorityValidationStrategy = authorityValidationStrategy;

    protected DiscoveryPolicy ForceTestedAuthorityValidationStrategy(DiscoveryPolicy policy)
    {
        if (policy == null)
        {
            throw new ArgumentNullException(nameof(policy));
        }

        policy.AuthorityValidationStrategy = _authorityValidationStrategy;
        return policy;
    }

    protected NetworkHandler GetHandler(string issuer, string endpointBase = null, string alternateEndpointBase = null)
    {
        if (endpointBase == null)
        {
            endpointBase = issuer;
        }

        if (alternateEndpointBase == null)
        {
            alternateEndpointBase = issuer;
        }

        var discoFileName = FileName.Create("discovery_variable.json");
        var raw = File.ReadAllText(discoFileName);

        var document = raw.Replace("{issuer}", issuer)
                          .Replace("{endpointBase}", endpointBase)
                          .Replace("{alternateEndpointBase}", alternateEndpointBase);

        var jwksFileName = FileName.Create("discovery_jwks.json");
        var jwks = File.ReadAllText(jwksFileName);

        var handler = new NetworkHandler(request =>
        {
            if (request.RequestUri.AbsoluteUri.EndsWith("jwks"))
            {
                return jwks;
            }

            return document;
        }, HttpStatusCode.OK);

        return handler;
    }

    private async Task<DiscoveryDocumentResponse> GetDiscoveryDocumentAsync(string authority, string endpointBase, params string[] additionalEndpointBaseAddresses)
    {
        var policy = ForceTestedAuthorityValidationStrategy(new DiscoveryPolicy
        {
            RequireHttps = true,
            ValidateIssuerName = true,
            ValidateEndpoints = true
        });

        foreach (var address in additionalEndpointBaseAddresses)
        {
            policy.AdditionalEndpointBaseAddresses.Add(address);
        }

        var client = new HttpClient(GetHandler(authority, endpointBase));
        return await client.GetDiscoveryDocumentAsync(new DiscoveryDocumentRequest
        {
            Address = authority,
            Policy = policy
        }, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("https://authority/tenant1-other")]
    [InlineData("https://authority/tenant10")]
    [InlineData("https://authority/tenant1/../tenant2")]
    [InlineData("https://authority/tenant1/./../tenant2")]
    [InlineData("https://authority/tenant1/%2e%2e/tenant2")]
    [InlineData("https://authority/tenant1/%2E%2E/tenant2")]
    [InlineData("https://authority/tenant1/.%2e/tenant2")]
    [InlineData("https://authority/tenant1/..%2ftenant2")]
    [InlineData("https://authority/tenant1/..%2Ftenant2")]
    [InlineData("https://authority/tenant1/..%5ctenant2")]
    [InlineData("https://authority/tenant1/sub/../../tenant2")]
    [InlineData("https://authority/tenant1/%252e%252e/tenant2")]
    [InlineData("https://authority/tenant1/..;x/tenant2")]
    [InlineData("https://authority/tenant1/.;x/../../tenant2")]
    [InlineData("https://authority/tenant1/..%2ftenant2/../connect")]
    [InlineData("https://authority/tenant1/;x/..%2ftenant2")]
    [InlineData("https://authority/tenant1/sub/../other")]
    [InlineData("https://authority/tenant1/./sub")]
    [InlineData("https://authority/tenant1/%2e/sub")]
    [InlineData("https://authority/tenant1/sub%2fother")]
    [InlineData("https://authority/tenant1/..;x")]
    [InlineData("https://authority/tenant1//../tenant2")]
    [InlineData("https://authority/tenant1@other.example/tenant1")]
    public async Task When_authority_has_a_path_and_endpoint_is_outside_that_path_then_policy_error(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase);

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Invalid base address for endpoint");
    }

    [Theory]
    [InlineData("https://authority/tenant1")]
    [InlineData("https://authority/tenant1/sub")]
    [InlineData("https://authority/tenant1/tenant1-other")]
    [InlineData("https://authority/tenant1/sub;x")]
    [InlineData("https://authority/tenant1/sub%20name")]
    [InlineData("https://authority/tenant1/100%25")]
    [InlineData("https://authority/tenant1/100%25/sub")]
    [InlineData("https://authority/tenant1//sub")]
    public async Task When_authority_has_a_path_and_endpoint_is_within_that_path_then_endpoint_is_accepted(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase);

        disco.IsError.ShouldBeFalse(disco.Error);
    }

    [Theory]
    [InlineData("https://authority/shared", "https://authority/shared")]
    [InlineData("https://authority/shared", "https://authority/shared/sub")]
    [InlineData("https://authority/shared/", "https://authority/shared")]
    [InlineData("https://authority/shared/", "https://authority/shared/sub")]
    public async Task When_endpoint_is_within_an_additional_endpoint_base_address_then_endpoint_is_accepted(string additionalBaseAddress, string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase, additionalBaseAddress);

        disco.IsError.ShouldBeFalse(disco.Error);
    }

    [Theory]
    [InlineData("https://authority/shared", "https://authority/shared-other")]
    [InlineData("https://authority/shared", "https://authority/shared/../tenant2")]
    [InlineData("https://authority/shared", "https://authority/shared/%2e%2e/tenant2")]
    [InlineData("https://authority/shared/", "https://authority/shared-other")]
    [InlineData("https://authority/shared/", "https://authority/shared/../tenant2")]
    public async Task When_endpoint_is_outside_an_additional_endpoint_base_address_then_policy_error(string additionalBaseAddress, string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase, additionalBaseAddress);

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Invalid base address for endpoint");
    }

    [Theory]
    [InlineData("https://authority/org/tenant1-other")]
    [InlineData("https://authority/org/tenant2")]
    [InlineData("https://authority/org")]
    [InlineData("https://authority/org/tenant1/../tenant2")]
    [InlineData("https://authority/org/tenant1/%2e%2e/tenant2")]
    [InlineData("https://authority/org/tenant1/../../org2/tenant1")]
    [InlineData("https://authority/other/tenant1")]
    [InlineData("https://authority/org/tenant1/%2f..%2f..%2forg/tenant1")]
    [InlineData("https://authority/org/tenant1//..%2f..%2forg/tenant1")]
    [InlineData("https://authority/org/tenant1/%5c..%5c..%5corg/tenant1")]
    [InlineData("https://authority/org/tenant1/sub/../other")]
    public async Task When_authority_has_a_path_with_several_segments_and_endpoint_is_outside_that_path_then_policy_error(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/org/tenant1", endpointBase);

        disco.IsError.ShouldBeTrue();
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Invalid base address for endpoint");
    }

    [Theory]
    [InlineData("https://authority/org/tenant1")]
    [InlineData("https://authority/org/tenant1/sub")]
    public async Task When_authority_has_a_path_with_several_segments_and_endpoint_is_within_that_path_then_endpoint_is_accepted(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/org/tenant1", endpointBase);

        disco.IsError.ShouldBeFalse(disco.Error);
    }

    [Theory]
    [InlineData("https://authority")]
    [InlineData("https://authority/tenant2")]
    [InlineData("https://authority/tenant1/../tenant2")]
    [InlineData("https://authority/%2e%2e/tenant2")]
    [InlineData("https://authority/%252e%252e/tenant2")]
    [InlineData("https://authority/..;x/tenant2")]
    public async Task When_authority_has_no_path_then_endpoints_on_any_path_of_its_host_are_accepted(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority", endpointBase);

        disco.IsError.ShouldBeFalse(disco.Error);
    }
}
