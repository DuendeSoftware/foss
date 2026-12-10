// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;
using System.Text.Json;
using Duende.IdentityModel.Client;

namespace Duende.AccessTokenManagement.Internal;

internal static class ProtocolResponseFailure
{
    public static TokenFailureKind Kind(ProtocolResponse response)
    {
        if (response.HttpResponse == null)
        {
            return TokenFailureKind.NoResponse;
        }

        return (int)response.HttpResponse.StatusCode >= 400
            ? TokenFailureKind.ErrorResponse
            : TokenFailureKind.InvalidResponse;
    }

    public static HttpStatusCode? StatusCode(ProtocolResponse response) => response.HttpResponse?.StatusCode;

    public static FailedResult ToFailedResult(this TokenResponse response, string error, string? errorDescription) =>
        new(error, errorDescription)
        {
            StatusCode = StatusCode(response),
            Kind = Kind(response),
            OAuthError = BodyString(response, "error"),
            OAuthErrorDescription = BodyString(response, "error_description")
        };

    // IdentityModel's IsError throws when the body is valid JSON but not an object, so check this before reading it.
    public static bool HasNonObjectBody(ProtocolResponse response) =>
        response.Json is { ValueKind: not JsonValueKind.Object and not JsonValueKind.Undefined };

    public static FailedResult ToNonObjectBodyFailure(this TokenResponse response, string? errorDescription) =>
        new("Token endpoint returned a JSON body that is not an object", errorDescription)
        {
            StatusCode = StatusCode(response),
            Kind = Kind(response)
        };

    private static string? BodyString(ProtocolResponse response, string name) =>
        response.Json is { ValueKind: JsonValueKind.Object } json
        && json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
