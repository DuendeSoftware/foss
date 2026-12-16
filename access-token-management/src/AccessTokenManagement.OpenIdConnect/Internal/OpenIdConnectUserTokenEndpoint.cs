// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Duende.AccessTokenManagement.DPoP;
using Duende.AccessTokenManagement.Internal;
using Duende.AccessTokenManagement.OTel;

using Duende.IdentityModel;
using Duende.IdentityModel.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Duende.AccessTokenManagement.OpenIdConnect.Internal;

/// <summary>
/// Implements token endpoint operations using IdentityModel
/// </summary>
internal class OpenIdConnectUserTokenEndpoint(
    AccessTokenManagementMetrics metrics,
    IOpenIdConnectConfigurationService configurationService,
    IOptions<UserTokenManagementOptions> options,
    IClientAssertionService clientAssertionService,
    IDPoPProofService dPoPProofService,
    ILogger<OpenIdConnectUserTokenEndpoint> logger) : IOpenIdConnectUserTokenEndpoint
{
    private const string AccessTokenOptionName =
        nameof(UserTokenManagementOptions) + "." + nameof(UserTokenManagementOptions.MaxAccessTokenLength);

    private const string RefreshTokenOptionName =
        nameof(UserTokenManagementOptions) + "." + nameof(UserTokenManagementOptions.MaxRefreshTokenLength);

    private const string IdentityTokenOptionName =
        nameof(UserTokenManagementOptions) + "." + nameof(UserTokenManagementOptions.MaxIdentityTokenLength);

    private const string ScopeOptionName =
        nameof(UserTokenManagementOptions) + "." + nameof(UserTokenManagementOptions.MaxScopeLength);

    /// <inheritdoc/>
    public async Task<TokenResult<UserToken>> RefreshAccessTokenAsync(
        UserRefreshToken refreshToken,
        UserTokenRequestParameters parameters,
        CT ct = default)
    {
        var oidc = await configurationService
            .GetOpenIdConnectConfigurationAsync(parameters.ChallengeScheme, ct)
            .ConfigureAwait(false);

        // Add the ClientID to all subsequent log messages
        using var logScope = logger.BeginScope(
            (OTelParameters.ClientId, oidc.ClientId)
        );

        var tokenEndpoint = oidc.TokenEndpoint ?? throw new InvalidOperationException("TokenEndpoint is null");

        logger.RefreshingAccessTokenUsingRefreshToken(LogLevel.Trace, refreshToken.RefreshToken, hashAlgorithm: Crypto.HashData);

        var request = new RefreshTokenRequest
        {
            Address = tokenEndpoint.ToString(),
            ClientId = oidc.ClientId.ToString(),
            ClientSecret = oidc.ClientSecret.ToString(),
            ClientCredentialStyle = options.Value.ClientCredentialStyle,
            RefreshToken = refreshToken.RefreshToken.ToString(),
            Parameters = parameters.Parameters
        };

        request.Options.TryAdd(ClientCredentialsTokenManagementDefaults.TokenRequestParametersOptionsName, parameters);

        if (parameters.Scope != null)
        {
            request.Scope = parameters.Scope.ToString();
        }

        if (parameters.Resource != null)
        {
            request.Resource.Add(parameters.Resource.Value.ToString());
        }

        if (parameters.Assertion != null)
        {
            request.ClientAssertion = parameters.Assertion;
            request.ClientCredentialStyle = ClientCredentialStyle.PostBody;
        }
        else
        {
            var assertion = await clientAssertionService
                .GetClientAssertionAsync(
                    clientName: oidc.Scheme.ToClientName(),
                    parameters,
                    ct)
                .ConfigureAwait(false);

            if (assertion != null)
            {
                request.ClientAssertion = assertion;
                request.ClientCredentialStyle = ClientCredentialStyle.PostBody;
            }
        }

        var dPoPJsonWebKey = refreshToken.DPoPProofKey;
        if (dPoPJsonWebKey != null)
        {
            var proof = await dPoPProofService.CreateProofTokenAsync(new DPoPProofRequest
            {
                Url = tokenEndpoint,
                Method = HttpMethod.Post,
                DPoPProofKey = dPoPJsonWebKey.Value,
            }, ct);

            request.DPoPProofToken = proof;
        }

        logger.SendingRefreshTokenRequest(LogLevel.Debug, tokenEndpoint);
        var response = await oidc.HttpClient!.RequestRefreshTokenAsync(request, ct).ConfigureAwait(false);

        // See if there was a dPoP nonce error and if we can retry
        if (!ProtocolResponseFailure.HasNonObjectBody(response)
            && response.IsError
            && (DPoPErrors.IsDPoPError(response.Error))
            && dPoPJsonWebKey != null
            && response.DPoPNonce != null)
        {
            logger.DPoPErrorDuringTokenRefreshWillRetryWithServerNonce(LogLevel.Debug, response.ErrorDescription);

            var dPoPProofRequest = new DPoPProofRequest
            {
                Url = tokenEndpoint,
                Method = HttpMethod.Post,
                DPoPProofKey = dPoPJsonWebKey.Value,
                DPoPNonce = DPoPNonce.ParseOrDefault(response.DPoPNonce)
            };
            var proof = await dPoPProofService.CreateProofTokenAsync(dPoPProofRequest, ct);

            request.DPoPProofToken = proof;

            // Regenerate the client assertion to ensure a fresh jti on retry.
            // Only apply when using the service-based assertion path (not the static Assertion parameter).
            if (parameters.Assertion == null)
            {
                var freshAssertion = await clientAssertionService
                    .GetClientAssertionAsync(
                        clientName: oidc.Scheme.ToClientName(),
                        parameters,
                        ct)
                    .ConfigureAwait(false);

                if (freshAssertion != null)
                {
                    request.ClientAssertion = freshAssertion;
                    request.ClientCredentialStyle = ClientCredentialStyle.PostBody;
                }
            }

            if (request.DPoPProofToken != null)
            {
                metrics.DPoPNonceErrorRetry(ClientId.Parse(request.ClientId), response.Error);
                response = await oidc.HttpClient!.RequestRefreshTokenAsync(request, ct).ConfigureAwait(false);
            }
        }

        if (ProtocolResponseFailure.HasNonObjectBody(response))
        {
            var invalidBody = response.ToNonObjectBodyFailure(null);
            logger.FailedToRefreshAccessToken(LogLevel.Warning, invalidBody.StatusCode, invalidBody.Error, null, null);
            metrics.TokenRetrievalFailed(request.ClientId, AccessTokenManagementMetrics.TokenRequestType.User, invalidBody.Error);
            return invalidBody;
        }

        if (response.IsError)
        {
            var failure = response.ToFailedResult(
                response.Error ?? "Failed to acquire access token",
                response.ErrorDescription);
            logger.FailedToRefreshAccessToken(LogLevel.Warning, failure.StatusCode, response.Error, failure.OAuthError, response.ErrorDescription);
            metrics.TokenRetrievalFailed(request.ClientId, AccessTokenManagementMetrics.TokenRequestType.User, response.Error);
            return failure;
        }

        metrics.TokenRetrieved(request.ClientId, AccessTokenManagementMetrics.TokenRequestType.User);
        var managementOptions = options.Value;
        var token = new UserToken()
        {
            IdentityToken = TokenParsing.ParseIdentityTokenOrDefault(
                response.IdentityToken,
                managementOptions.MaxIdentityTokenLength,
                IdentityTokenOptionName),
            AccessToken = TokenParsing.ParseAccessToken(
                response.AccessToken ?? throw new InvalidOperationException("No access token present"),
                managementOptions.MaxAccessTokenLength,
                AccessTokenOptionName),
            AccessTokenType = AccessTokenType.ParseOrDefault(response.TokenType),
            DPoPJsonWebKey = dPoPJsonWebKey,
            Expiration = response.ExpiresIn == 0
                ? DateTimeOffset.MaxValue
                : DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn),
            RefreshToken = response.RefreshToken == null
                ? refreshToken.RefreshToken // use input refresh token if none is returned
                : TokenParsing.ParseRefreshToken(
                    response.RefreshToken,
                    managementOptions.MaxRefreshTokenLength,
                    RefreshTokenOptionName),
            Scope = TokenParsing.ParseScopeOrDefault(
                response.Scope,
                managementOptions.MaxScopeLength,
                ScopeOptionName),
            ClientId = oidc.ClientId
        };

        logger.UserAccessTokenRefreshed(LogLevel.Debug, token.AccessTokenType, token.Expiration);
        return token;
    }

    /// <inheritdoc/>
    public async Task RevokeRefreshTokenAsync(
        UserRefreshToken userToken,
        UserTokenRequestParameters parameters,
        CT ct = default)
    {
        var refreshToken = userToken.RefreshToken;

        logger.RevokingRefreshToken(LogLevel.Trace, refreshToken, hashAlgorithm: Crypto.HashData);

        var oidc = await configurationService
            .GetOpenIdConnectConfigurationAsync(parameters.ChallengeScheme, ct)
            .ConfigureAwait(false);

        var revocationEndpoint = oidc.RevocationEndpoint ??
                                 throw new InvalidOperationException("Revocation endpoint is null");

        var request = new TokenRevocationRequest
        {
            Address = revocationEndpoint.ToString(),

            ClientId = oidc.ClientId.ToString(),
            ClientSecret = oidc.ClientSecret.ToString(),
            ClientCredentialStyle = options.Value.ClientCredentialStyle,

            Token = refreshToken.ToString(),
            TokenTypeHint = OidcConstants.TokenTypes.RefreshToken,
            Parameters = parameters.Parameters
        };

        request.Options.TryAdd(ClientCredentialsTokenManagementDefaults.TokenRequestParametersOptionsName, parameters);

        if (parameters.Assertion != null)
        {
            request.ClientAssertion = parameters.Assertion;
            request.ClientCredentialStyle = ClientCredentialStyle.PostBody;
        }
        else
        {
            var assertion = await clientAssertionService.GetClientAssertionAsync(
                oidc.Scheme.ToClientName(), parameters, ct).ConfigureAwait(false);
            if (assertion != null)
            {
                request.ClientAssertion = assertion;
                request.ClientCredentialStyle = ClientCredentialStyle.PostBody;
            }
        }

        logger.SendingTokenRevocationRequest(LogLevel.Debug, revocationEndpoint);
        var response = await oidc.HttpClient!.RevokeTokenAsync(request, ct).ConfigureAwait(false);

        if (response.IsError)
        {
            logger.FailedToRevokeAccessToken(LogLevel.Warning, response.Error);
        }
    }
}
