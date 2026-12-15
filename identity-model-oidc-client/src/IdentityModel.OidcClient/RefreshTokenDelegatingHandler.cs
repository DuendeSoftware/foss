// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using Duende.IdentityModel.OidcClient.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Duende.IdentityModel.OidcClient;

/// <summary>
/// HTTP message delegating handler that encapsulates token handling and refresh
/// </summary>
public class RefreshTokenDelegatingHandler : DelegatingHandler
{
    private static readonly TimeSpan MaxRefreshBeforeExpiration = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
    private readonly OidcClient _oidcClient;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider = TimeProvider.System;

    private string _accessToken;
    private string _accessTokenType;
    private string _refreshToken;

    // Monotonic timestamp (TimeProvider.GetTimestamp) after which the access token is treated as expired; null when its lifetime is unknown.
    private long? _accessTokenRefreshAt;

    private bool _disposed;

    /// <summary>
    /// Gets or sets the timeout
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets the current access token
    /// </summary>
    public string AccessToken
    {
        get
        {
            if (_lock.Wait(Timeout))
            {
                try
                {
                    return _accessToken;
                }
                finally
                {
                    _lock.Release();
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Gets the current refresh token
    /// </summary>
    public string RefreshToken
    {
        get
        {
            if (_lock.Wait(Timeout))
            {
                try
                {
                    return _refreshToken;
                }
                finally
                {
                    _lock.Release();
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Occurs when the tokens were refreshed successfully
    /// </summary>
    public event EventHandler<TokenRefreshedEventArgs> TokenRefreshed = delegate { };

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshTokenDelegatingHandler" /> class.
    /// </summary>
    /// <param name="oidcClient">The oidc client.</param>
    /// <param name="accessToken">The access token.</param>
    /// <param name="refreshToken">The refresh token.</param>
    /// <param name="tokenType">The token type.</param>
    /// <param name="innerHandler">The inner handler.</param>
    /// <exception cref="ArgumentNullException">oidcClient</exception>
    public RefreshTokenDelegatingHandler(OidcClient oidcClient, string accessToken, string refreshToken, string tokenType = "Bearer", HttpMessageHandler innerHandler = null)
    {
        _oidcClient = oidcClient ?? throw new ArgumentNullException(nameof(oidcClient));
        _accessToken = accessToken;
        _accessTokenType = tokenType;

        _logger = _oidcClient.Options.LoggerFactory.CreateLogger<RefreshTokenDelegatingHandler>();

        if (refreshToken.IsMissing())
        {
            throw new ArgumentNullException(nameof(refreshToken));
        }

        _refreshToken = refreshToken;

        if (innerHandler != null)
        {
            InnerHandler = innerHandler;
        }
    }

    internal RefreshTokenDelegatingHandler(
        OidcClient oidcClient,
        string accessToken,
        int accessTokenExpiresIn,
        long accessTokenIssuedAt,
        string refreshToken,
        string tokenType,
        HttpMessageHandler innerHandler,
        TimeProvider timeProvider)
        : this(oidcClient, accessToken, refreshToken, tokenType, innerHandler)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        if (accessToken.IsPresent())
        {
            _accessTokenRefreshAt = GetRefreshAt(accessTokenIssuedAt, accessTokenExpiresIn);
        }
    }

    /// <summary>
    /// Sends an HTTP request to the inner handler to send to the server as an asynchronous operation.
    /// </summary>
    /// <param name="request">The HTTP request message to send to the server.</param>
    /// <param name="cancellationToken">A cancellation token to cancel operation.</param>
    /// <returns>
    /// Returns <see cref="T:System.Threading.Tasks.Task`1" />. The task object representing the asynchronous operation.
    /// </returns>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (accessToken, expired) = await GetAccessTokenAsync(cancellationToken);
        var refreshFailed = false;
        if (accessToken.IsMissing() || expired)
        {
            string refreshedAccessToken;
            try
            {
                refreshedAccessToken = await RefreshTokensAsync(accessToken, cancellationToken);
            }
            catch (Exception ex) when (accessToken.IsPresent() && !cancellationToken.IsCancellationRequested && IsTransientRefreshFailure(ex))
            {
                // The current token may still be accepted, so an unreachable token endpoint or discovery document must not fail this request.
                _logger.LogWarning("Refreshing the access token before it expires failed ({exceptionType}: {message}); sending the request with the current access token", ex.GetType().Name, ex.Message);
                refreshedAccessToken = null;
            }

            if (refreshedAccessToken != null)
            {
                accessToken = refreshedAccessToken;
            }
            else if (accessToken.IsMissing())
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };
            }
            else
            {
                // Send with the current token: the API decides whether it is still accepted. Don't ask the token endpoint again for this request.
                refreshFailed = true;
            }
        }

        request.Headers.Authorization = new AuthenticationHeaderValue(_accessTokenType, accessToken);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.Unauthorized || refreshFailed)
        {
            return response;
        }

        var newAccessToken = await RefreshTokensAsync(accessToken, cancellationToken);
        if (newAccessToken == null)
        {
            return response;
        }

        response.Dispose(); // This 401 response will not be used for anything so is disposed to unblock the socket.

        request.Headers.Authorization = new AuthenticationHeaderValue(_accessTokenType, newAccessToken);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases the unmanaged resources used by the <see cref="T:System.Net.Http.DelegatingHandler" />, and optionally disposes of the managed resources.
    /// </summary>
    /// <param name="disposing">true to release both managed and unmanaged resources; false to releases only unmanaged resources.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _lock.Dispose();
        }

        base.Dispose(disposing);
    }

    // Returns the access token to use instead of rejectedAccessToken, or null when the refresh failed.
    // When another request has already replaced rejectedAccessToken, its token is reused instead of calling the token endpoint again.
    private async Task<string> RefreshTokensAsync(string rejectedAccessToken, CancellationToken cancellationToken)
    {
        if (await _lock.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                if (_accessToken.IsPresent() && _accessToken != rejectedAccessToken)
                {
                    return _accessToken;
                }

                if (_refreshToken.IsMissing())
                {
                    return null;
                }

                var requestedAt = _timeProvider.GetTimestamp();
                var response = await _oidcClient.RefreshTokenAsync(
                    _refreshToken,
                    backChannelParameters: null,
                    scope: null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!response.IsError)
                {
                    _accessToken = response.AccessToken;
                    _accessTokenRefreshAt = GetRefreshAt(requestedAt, response.ExpiresIn);
                    if (!response.RefreshToken.IsMissing())
                    {
                        _refreshToken = response.RefreshToken;
                    }

#pragma warning disable 4014
                    Task.Run(() =>
                    {
                        foreach (EventHandler<TokenRefreshedEventArgs> del in TokenRefreshed.GetInvocationList())
                        {
                            try
                            {
                                del(this, new TokenRefreshedEventArgs(response.AccessToken, response.RefreshToken, response.ExpiresIn, response.IdentityToken));
                            }
                            catch { }
                        }
                    }).ConfigureAwait(false);
#pragma warning restore 4014

                    return _accessToken;
                }

                _logger.LogError("Failed on RefreshTokensAsync: {error} - {description}", response.Error, response.ErrorDescription);
            }
            finally
            {
                _lock.Release();
            }
        }

        return null;
    }

    private async Task<(string AccessToken, bool Expired)> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (await _lock.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                return (_accessToken, IsAccessTokenExpired());
            }
            finally
            {
                _lock.Release();
            }
        }

        return (null, false);
    }

    private bool IsAccessTokenExpired() =>
        _accessTokenRefreshAt is { } refreshAt && _timeProvider.GetTimestamp() >= refreshAt;

    // Timeouts, network errors and an unreachable discovery document are transient. Configuration errors stay fatal.
    private static bool IsTransientRefreshFailure(Exception ex) =>
        ex is OperationCanceledException or HttpRequestException or DiscoveryDocumentUnavailableException;

    // expires_in is optional (RFC 6749 section 5.1). Without it the lifetime is unknown and only a 401 triggers a refresh.
    // The token is refreshed a little before it expires, so it doesn't expire on its way to the API:
    // 30 seconds early, or halfway through its lifetime for tokens that live less than a minute.
    private long? GetRefreshAt(long issuedAt, int expiresIn)
    {
        if (expiresIn <= 0)
        {
            return null;
        }

        var lifetime = TimeSpan.FromSeconds(expiresIn);
        var refreshBeforeExpiration = lifetime / 2 < MaxRefreshBeforeExpiration ? lifetime / 2 : MaxRefreshBeforeExpiration;
        var usableFor = lifetime - refreshBeforeExpiration;
        return issuedAt + (long)(usableFor.TotalSeconds * _timeProvider.TimestampFrequency);
    }
}
