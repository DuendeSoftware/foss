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

    private const string OutsidePath = "an endpoint outside the authority's path must not be trusted";
    private const string Ambiguous = "an endpoint whose path a server could resolve differently must not be trusted";
    private const string InsidePath = "an endpoint within the authority's path must be trusted";
    private const string DifferentPort = "an endpoint on a different port must not be trusted";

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
    [InlineData("https://authority/tenant1/..;x")]
    [InlineData("https://authority/tenant1//../tenant2")]
    [InlineData("https://authority/tenant1@other.example/tenant1")]
    [InlineData("https://authority/tenant1/.\\t./tenant2")]
    [InlineData("https://authority/tenant1/.\\r\\n./tenant2")]
    [InlineData("https://authority/tenant1/..%09/tenant2")]
    [InlineData("https://authority/tenant1/.%0d%0a./tenant2")]
    [InlineData("https://authority/tenant1/..%20/tenant2")]
    [InlineData("https://authority/tenant1/.%20./tenant2")]
    [InlineData("https://authority/tenant1/..%c2%a0/tenant2")]
    public async Task When_authority_has_a_path_and_endpoint_is_outside_that_path_then_policy_error(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase);

        disco.IsError.ShouldBeTrue(OutsidePath);
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Invalid base address for endpoint");
    }

    [Theory]
    [InlineData("https://authority/tenant1/sub/../other")]
    [InlineData("https://authority/tenant1/./sub")]
    [InlineData("https://authority/tenant1/%2e/sub")]
    [InlineData("https://authority/tenant1/sub%2fother")]
    [InlineData("https://authority/tenant1/sub%5cother")]
    [InlineData("https://authority/tenant1/sub\\tname")]
    [InlineData("https://authority/tenant1/sub%09name")]
    public async Task When_authority_has_a_path_and_endpoint_path_needs_resolving_then_policy_error_even_if_it_stays_within_that_path(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase);

        disco.IsError.ShouldBeTrue(Ambiguous);
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Invalid base address for endpoint");
    }

    [Theory]
    [InlineData("https://authority/tenant1/.. ")]
    [InlineData("https://authority/tenant1/..\t")]
    [InlineData("https://authority/tenant1/.\t./tenant2")]
    [InlineData("https://authority/tenant1/sub\t?x=1")]
    [InlineData("https://authority/tenant1/sub\t#x")]
    [InlineData("https://authority/tenant1/sub\n?x=1")]
    [InlineData("https://authority/tenant1/sub\t/")]
    [InlineData("https://authority/tenant1/sub\r/")]
    [InlineData("https://authority/tenant1/sub\n/")]
    [InlineData("https://authority/tenant1/..\t/")]
    [InlineData("https://authority/tenant1/.. /")]
    public void When_authority_has_a_path_and_endpoint_has_whitespace_or_control_characters_in_its_path_then_endpoint_is_rejected(string endpoint)
    {
        var strategy = ForceTestedAuthorityValidationStrategy(new DiscoveryPolicy()).AuthorityValidationStrategy;

        var result = strategy.IsEndpointValid(endpoint, ["https://authority/tenant1"]);

        result.Success.ShouldBeFalse(OutsidePath);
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
    [InlineData("https://authority/tenant1/sub ")]
    [InlineData("https://authority/tenant1/sub\u00A0name")]
    [InlineData("https://authority/tenant1/subu{00A0}name")]
    [InlineData("https://authority:443/tenant1")]
    [InlineData("https://authority:443/tenant1/sub")]
    public async Task When_authority_has_a_path_and_endpoint_is_within_that_path_then_endpoint_is_accepted(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase);

        disco.IsError.ShouldBeFalse($"{InsidePath}: {disco.Error}");
    }

    [Theory]
    [InlineData("https://authority/shared", "https://authority/shared")]
    [InlineData("https://authority/shared", "https://authority/shared/sub")]
    [InlineData("https://authority/shared/", "https://authority/shared")]
    [InlineData("https://authority/shared/", "https://authority/shared/sub")]
    public async Task When_endpoint_is_within_an_additional_endpoint_base_address_then_endpoint_is_accepted(string additionalBaseAddress, string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/tenant1", endpointBase, additionalBaseAddress);

        disco.IsError.ShouldBeFalse($"{InsidePath}: {disco.Error}");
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

        disco.IsError.ShouldBeTrue(OutsidePath);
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
    public async Task When_authority_has_a_path_with_several_segments_and_endpoint_is_outside_that_path_then_policy_error(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/org/tenant1", endpointBase);

        disco.IsError.ShouldBeTrue(OutsidePath);
        disco.ErrorType.ShouldBe(ResponseErrorType.PolicyViolation);
        disco.Error.ShouldStartWith("Invalid base address for endpoint");
    }

    [Theory]
    [InlineData("https://authority/org/tenant1")]
    [InlineData("https://authority/org/tenant1/sub")]
    public async Task When_authority_has_a_path_with_several_segments_and_endpoint_is_within_that_path_then_endpoint_is_accepted(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority/org/tenant1", endpointBase);

        disco.IsError.ShouldBeFalse($"{InsidePath}: {disco.Error}");
    }

    [Theory]
    [InlineData("https://authority")]
    [InlineData("https://authority/tenant2")]
    [InlineData("https://authority/tenant1/../tenant2")]
    [InlineData("https://authority/%2e%2e/tenant2")]
    [InlineData("https://authority/%252e%252e/tenant2")]
    [InlineData("https://authority/..;x/tenant2")]
    [InlineData("https://authority:443")]
    [InlineData("https://authority:443/tenant2")]
    public async Task When_authority_has_no_path_then_endpoints_on_any_path_of_its_host_are_accepted(string endpointBase)
    {
        var disco = await GetDiscoveryDocumentAsync("https://authority", endpointBase);

        disco.IsError.ShouldBeFalse($"{InsidePath}: {disco.Error}");
    }

    [Theory]
    [InlineData("https://authority", "https://authority:443/connect/token")]
    [InlineData("https://authority:443", "https://authority/connect/token")]
    [InlineData("https://authority/tenant1", "https://authority:443/tenant1/connect/token")]
    [InlineData("http://authority", "http://authority:80/connect/token")]
    [InlineData("https://authority", "https://authority:0443/connect/token")]
    [InlineData("http://authority", "http://authority:080/connect/token")]
    [InlineData("https://authority:0443/tenant1", "https://authority/tenant1/connect/token")]
    public void When_only_one_side_writes_the_default_port_then_endpoint_is_accepted(string baseAddress, string endpoint)
    {
        var strategy = ForceTestedAuthorityValidationStrategy(new DiscoveryPolicy()).AuthorityValidationStrategy;

        var result = strategy.IsEndpointValid(endpoint, [baseAddress]);

        result.Success.ShouldBeTrue($"{InsidePath}: {result.ErrorMessage}");
    }

    [Theory]
    [InlineData("https://authority", "https://authority:5000/connect/token")]
    [InlineData("https://authority:5000", "https://authority/connect/token")]
    [InlineData("https://authority", "https://authority:04430/connect/token")]
    public void When_endpoint_and_base_address_have_different_ports_then_endpoint_is_rejected(string baseAddress, string endpoint)
    {
        var strategy = ForceTestedAuthorityValidationStrategy(new DiscoveryPolicy()).AuthorityValidationStrategy;

        var result = strategy.IsEndpointValid(endpoint, [baseAddress]);

        result.Success.ShouldBeFalse(DifferentPort);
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
}
