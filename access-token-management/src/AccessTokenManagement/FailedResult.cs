// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;

namespace Duende.AccessTokenManagement;

/// <summary>
/// Represents a protocol-level token acquisition failure.
/// <see cref="StatusCode"/>, <see cref="Kind"/>, <see cref="OAuthError"/> and <see cref="OAuthErrorDescription"/>
/// describe the failed token request.
/// </summary>
/// <param name="Error">The OAuth/OIDC error code.</param>
/// <param name="ErrorDescription">An optional error description from the token endpoint.</param>
public sealed record FailedResult(string Error, string? ErrorDescription = null) : TokenResult
{
    /// <summary>
    /// The HTTP status code of the response, or null when no response was received.
    /// </summary>
    public HttpStatusCode? StatusCode { get; init; }

    /// <summary>
    /// Why the request failed, or null when not set, for example for a failure created by a custom implementation.
    /// </summary>
    public TokenFailureKind? Kind { get; init; }

    /// <summary>
    /// The <c>error</c> member of the token endpoint's JSON response body, whatever the status. Null when absent.
    /// </summary>
    public string? OAuthError { get; init; }

    /// <summary>
    /// The <c>error_description</c> member of the token endpoint's JSON response body, whatever the status. Null when absent.
    /// </summary>
    public string? OAuthErrorDescription { get; init; }

    /// <summary>
    /// Formats the failure details for logging and diagnostics.
    /// </summary>
    public override string ToString()
    {
        var description = string.IsNullOrEmpty(ErrorDescription) ? string.Empty : $" with description {ErrorDescription}";
        return $"Failed to retrieve access token due to {Error}{description}.";
    }
}
