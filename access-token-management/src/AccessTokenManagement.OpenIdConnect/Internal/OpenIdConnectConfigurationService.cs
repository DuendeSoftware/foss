// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.


using System.Net;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Duende.AccessTokenManagement.OpenIdConnect.Internal;

/// <inheritdoc />

internal class OpenIdConnectConfigurationService(
    IOptions<UserTokenManagementOptions> userAccessTokenManagementOptions,
    IOptionsMonitor<OpenIdConnectOptions> oidcOptionsMonitor,
    IAuthenticationSchemeProvider schemeProvider) : IOpenIdConnectConfigurationService
{
    /// <inheritdoc />
    public async Task<OpenIdConnectClientConfiguration> GetOpenIdConnectConfigurationAsync(
        Scheme? schemeName = null,
        CT ct = default)
    {
        var configScheme = schemeName ?? userAccessTokenManagementOptions.Value.ChallengeScheme;

        if (configScheme == null)
        {
            var defaultScheme = await schemeProvider.GetDefaultChallengeSchemeAsync().ConfigureAwait(false);

            if (defaultScheme is null)
            {
                throw new InvalidOperationException(
                    "No OpenID Connect authentication scheme configured for getting client configuration. Either set the scheme name explicitly or set the default challenge scheme");
            }

            configScheme = Scheme.Parse(defaultScheme.Name);
        }

        var options = oidcOptionsMonitor.Get(configScheme.ToString());

        OpenIdConnectConfiguration configuration;
        try
        {
            configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // IdentityModel records the metadata response status on an inner exception, not on the one it throws.
            // Its exception chain is not exposed: it can carry the metadata response body.
            HttpStatusCode? statusCode = null;
            for (var current = (Exception?)e; current != null && statusCode == null; current = current.InnerException)
            {
                statusCode = current.Data[HttpDocumentRetriever.StatusCode] as HttpStatusCode?;
            }

            throw new InvalidOperationException(
                $"Unable to load OpenID configuration for configured scheme: {e.Message}",
                new HttpRequestException(e.Message, null, statusCode));
        }

        if (configuration.TokenEndpoint == null)
        {
            throw new InvalidOperationException("Tokenendpoint is null");
        }

        return new OpenIdConnectClientConfiguration
        {
            Scheme = configScheme.Value,
            TokenEndpoint = new Uri(configuration.TokenEndpoint),
            RevocationEndpoint = configuration.RevocationEndpoint == null ? null : new Uri(configuration.RevocationEndpoint),
            ClientId = ClientId.Parse(options.ClientId ?? throw new InvalidOperationException("ClientId is null")),
            ClientSecret = options.ClientSecret == null ? null : ClientSecret.Parse(options.ClientSecret),
            HttpClient = options.Backchannel,
        };
    }
}
