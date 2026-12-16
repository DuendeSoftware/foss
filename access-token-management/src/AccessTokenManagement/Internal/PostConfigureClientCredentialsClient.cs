// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Duende.IdentityModel.Client;
using Microsoft.Extensions.Options;

namespace Duende.AccessTokenManagement.Internal;

internal sealed class PostConfigureClientCredentialsClient(IHttpClientFactory httpClientFactory)
    : IPostConfigureOptions<ClientCredentialsClient>
{
    public void PostConfigure(string? name, ClientCredentialsClient options) =>
        // Created unconditionally: post-configures registered later can still clear TokenEndpoint.
        // The lazy only runs when the final options have no TokenEndpoint.
        options.DiscoveredTokenEndpoint = new AsyncLazy<Uri>(() => GetTokenEndpointFromDiscoveryDocumentAsync(name, options));

    private async Task<Uri> GetTokenEndpointFromDiscoveryDocumentAsync(string? clientName, ClientCredentialsClient options)
    {
        if (string.IsNullOrWhiteSpace(options.Authority))
        {
            throw new InvalidOperationException($"No {nameof(options.TokenEndpoint)} or {nameof(options.Authority)} configured for client {clientName}");
        }

        var client = options.GetHttpClient(httpClientFactory);

        using var disco = await client.GetDiscoveryDocumentAsync(new DiscoveryDocumentRequest
        {
            Address = options.Authority,
            Policy = options.DiscoveryPolicy
        }).ConfigureAwait(false);

        if (disco.IsError)
        {
            var message = disco.ErrorType switch
            {
                ResponseErrorType.Http => $"Discovery endpoint {options.Authority} is unavailable: {disco.Error}",
                ResponseErrorType.PolicyViolation => $"Policy error while contacting the discovery endpoint {options.Authority}: {disco.Error}",
                ResponseErrorType.Exception => $"Error parsing discovery document from {options.Authority}: {disco.Error}",
                _ => $"Error retrieving discovery document from {options.Authority}: {disco.Error}"
            };

            throw new InvalidOperationException(
                message,
                new HttpRequestException(disco.Error, disco.Exception, disco.HttpResponse?.StatusCode));
        }

        if (string.IsNullOrWhiteSpace(disco.TokenEndpoint))
        {
            throw new InvalidOperationException($"No token endpoint found in discovery document for client {clientName}");
        }

        return new Uri(disco.TokenEndpoint, UriKind.Absolute);
    }
}
