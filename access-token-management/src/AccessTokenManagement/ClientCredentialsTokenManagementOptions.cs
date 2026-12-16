// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Microsoft.Extensions.Options;

namespace Duende.AccessTokenManagement;

/// <summary>
/// Client access token options
/// </summary>
public sealed class ClientCredentialsTokenManagementOptions
{
    /// <summary>
    /// Used to prefix the cache key
    /// </summary>
    public string CacheKeyPrefix { get; set; } = "Duende.AccessTokenManagement.Cache::";

    /// <summary>
    /// Prefix used for the nonce store key
    /// </summary>
    public string NonceStoreKeyPrefix { get; set; } = "Duende.AccessTokenManagement.DPoPNonceStore::";

    /// <summary>
    /// Value to subtract from token lifetime for the cache entry lifetime (defaults to 60 seconds)
    /// </summary>
    public int CacheLifetimeBuffer { get; set; } = 60;

    /// <summary>
    /// How long should client credentials be cached.
    ///
    /// If <see cref="UseCacheAutoTuning"/> is set to false, this value will be used as the default cache lifetime
    /// otherwise, this value will be used as the default cache lifetime for the first request of a specific token.
    /// </summary>
    public TimeSpan DefaultCacheLifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Whether to use the cache auto-tuning feature.
    /// This feature tries to use the actual expiration time of the token to set the cache entry lifetime.
    /// The first time we request an access token, we don't yet know the actual expiration time, so we'll use the
    /// <see cref="DefaultCacheLifetime"/>. 
    /// </summary>
    public bool UseCacheAutoTuning { get; set; }

    /// <summary>
    /// How long should the local cache for client credential tokens be valid for?
    ///
    /// By default,w e store them for 1 minute, but this can be overridden. After this period
    /// it will be retrieved from the remote cache.
    ///
    /// Set this value to null to use the same expiration as the remote cache.
    /// </summary>
    public TimeSpan? LocalCacheExpiration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The maximum accepted length of client credentials access tokens. The limit is applied to token endpoint
    /// responses, before a token is cached. Tokens read back from the cache are not checked again. The value must
    /// be greater than zero. The default is
    /// <see cref="AccessToken.MaxLength"/>. Raising it is a deliberate choice that increases memory use and
    /// cache entry size.
    /// </summary>
    public int MaxAccessTokenLength { get; set; } = AccessToken.MaxLength;

    /// <summary>
    /// The maximum accepted length of the scope returned by the token endpoint for client credentials tokens.
    /// The limit is applied to token endpoint responses, before a token is cached. Tokens read back from the
    /// cache are not checked again. Requested scopes are still limited to <see cref="Scope.MaxLength"/>. The
    /// value must be greater than zero. The default is <see cref="Scope.MaxLength"/>.
    /// </summary>
    public int MaxScopeLength { get; set; } = Scope.MaxLength;

    internal sealed class Validator : IValidateOptions<ClientCredentialsTokenManagementOptions>
    {
        public ValidateOptionsResult Validate(string? name, ClientCredentialsTokenManagementOptions options)
        {
            var errors = new List<string>();

            if (options.MaxAccessTokenLength <= 0)
            {
                errors.Add($"{nameof(ClientCredentialsTokenManagementOptions)}.{nameof(MaxAccessTokenLength)} must be greater than zero.");
            }

            if (options.MaxScopeLength <= 0)
            {
                errors.Add($"{nameof(ClientCredentialsTokenManagementOptions)}.{nameof(MaxScopeLength)} must be greater than zero.");
            }

            return errors.Count > 0
                ? ValidateOptionsResult.Fail(errors)
                : ValidateOptionsResult.Success;
        }
    }
}
