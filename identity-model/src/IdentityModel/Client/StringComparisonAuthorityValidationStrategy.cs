// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Duende.IdentityModel.Internal;

namespace Duende.IdentityModel.Client;

/// <summary>
/// Implementation of <see cref="IAuthorityValidationStrategy"/> based on <see cref="StringComparison"/>.
/// </summary>
/// <seealso cref="AuthorityUrlValidationStrategy"/>
public sealed class StringComparisonAuthorityValidationStrategy : IAuthorityValidationStrategy
{
    private readonly StringComparison _stringComparison;

    /// <summary>
    /// Constructor with <see cref="StringComparison"/> argument.
    /// </summary>
    /// <param name="stringComparison"></param>
    public StringComparisonAuthorityValidationStrategy(StringComparison stringComparison = StringComparison.Ordinal) => _stringComparison = stringComparison;

    /// <summary>
    /// String comparison between issuer and authority (trailing slash ignored).
    /// </summary>
    /// <param name="issuerName"></param>
    /// <param name="expectedAuthority"></param>
    /// <returns></returns>
    public AuthorityValidationResult IsIssuerNameValid(string issuerName, string expectedAuthority)
    {
        if (string.IsNullOrWhiteSpace(issuerName))
        {
            return AuthorityValidationResult.CreateError("Issuer name is missing");
        }

        if (string.Equals(issuerName.RemoveTrailingSlash(), expectedAuthority.RemoveTrailingSlash(), _stringComparison))
        {
            return AuthorityValidationResult.SuccessResult;
        }

        return AuthorityValidationResult.CreateError("Issuer name does not match authority: " + issuerName);
    }

    /// <summary>
    /// String "starts with" comparison between endpoint and allowed authorities. The match must end at a path
    /// segment boundary. When the authority has a path, the endpoint's path, as written, must not contain dot
    /// segments (also percent-encoded or with parameters), percent-encoded separators, double-encoded characters,
    /// whitespace or control characters, and its segments must start with the authority's segments.
    /// </summary>
    /// <param name="endpoint"></param>
    /// <param name="allowedAuthorities"></param>
    /// <returns></returns>
    public AuthorityValidationResult IsEndpointValid(string endpoint, IEnumerable<string> allowedAuthorities)
    {
        if (string.IsNullOrEmpty(endpoint))
        {
            return AuthorityValidationResult.CreateError("endpoint is empty");
        }

        Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUrl);

        foreach (var authority in allowedAuthorities)
        {
            if (endpointUrl != null &&
                EndpointBaseAddress.StartsWithBaseAddress(endpoint, authority, _stringComparison) &&
                Uri.TryCreate(authority, UriKind.Absolute, out var authorityUrl) &&
                EndpointBaseAddress.IsPathWithinBaseAddress(endpointUrl, authorityUrl, _stringComparison))
            {
                return AuthorityValidationResult.SuccessResult;
            }
        }

        var expectedBaseAddresses = string.Join(",", allowedAuthorities);
        return AuthorityValidationResult.CreateError($"Invalid base address for endpoint {endpoint}. Valid base addresses: {expectedBaseAddresses}.");
    }
}
