// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Duende.AccessTokenManagement.Internal;

namespace Duende.AccessTokenManagement;

/// <summary>
/// Describes why a token request failed. This is an open set: the library
/// provides well-known values, and custom implementations of the token store
/// and endpoint abstractions may create their own with <see cref="Parse"/>.
/// Compare with <c>==</c> against the well-known values and handle values
/// you don't recognize.
/// </summary>
[JsonConverter(typeof(StringValueJsonConverter<TokenFailureKind>))]
public readonly record struct TokenFailureKind : IStronglyTypedValue<TokenFailureKind>
{
    /// <summary>
    /// The maximum allowed length for the failure kind value.
    /// </summary>
    public const int MaxLength = 100;

    /// <summary>
    /// The library made no request, for example because there is no authenticated user or no tokens in the session.
    /// </summary>
    public static readonly TokenFailureKind NotRequested = new("not_requested");

    /// <summary>
    /// A request was sent but no HTTP response arrived, for example a refused connection or a DNS or TLS failure.
    /// </summary>
    public static readonly TokenFailureKind NoResponse = new("no_response");

    /// <summary>
    /// The server answered with an error status (4xx or 5xx), with or without an OAuth error body.
    /// See <see cref="FailedResult.StatusCode"/> and <see cref="FailedResult.OAuthError"/>.
    /// </summary>
    public static readonly TokenFailureKind ErrorResponse = new("error_response");

    /// <summary>
    /// A response with a non-error status (2xx or 3xx) arrived but could not be used, for example its body was not a JSON object,
    /// it was a redirect or carried an OAuth error.
    /// </summary>
    public static readonly TokenFailureKind InvalidResponse = new("invalid_response");

    /// <summary>
    /// Returns the string representation of the failure kind.
    /// </summary>
    public override string ToString() => Value;

    private static readonly ValidationRule<string>[] Validators = [
        ValidationRules.MaxLength(MaxLength)
    ];

    /// <summary>
    /// Initializes a new instance of <see cref="TokenFailureKind"/> with the specified value.
    /// </summary>
    /// <param name="value">The failure kind value.</param>
    private TokenFailureKind(string value) => Value = value;

    /// <summary>
    /// Throws an exception. You can't directly create this type without a value.
    /// </summary>
    /// <exception cref="InvalidOperationException"></exception>
    public TokenFailureKind() => throw new InvalidOperationException("Can't create null value");

    /// <summary>
    /// The string value of the failure kind.
    /// </summary>
    private string Value { get; }

    /// <summary>
    /// Implicitly converts an <see cref="TokenFailureKind"/> to a string.
    /// </summary>
    /// <param name="value">The <see cref="TokenFailureKind"/> to convert.</param>
    public static implicit operator string(TokenFailureKind value) => value.ToString();

    /// <summary>
    /// Attempts to parse the specified string into an <see cref="TokenFailureKind"/>.
    /// </summary>
    /// <param name="value">The value to parse.</param>
    /// <param name="parsed">The parsed <see cref="TokenFailureKind"/>, if successful.</param>
    /// <param name="errors">Any validation errors encountered during parsing.</param>
    /// <returns>True if parsing was successful; otherwise, false.</returns>
    public static bool TryParse(string value, [NotNullWhen(true)] out TokenFailureKind? parsed, out string[] errors) =>
        IStronglyTypedValue<TokenFailureKind>
            .TryBuildValidatedObject(value, Validators, out parsed, out errors);

    /// <summary>
    /// Creates a new <see cref="TokenFailureKind"/> from the specified string without validation.
    /// </summary>
    /// <param name="result">The string value.</param>
    static TokenFailureKind IStronglyTypedValue<TokenFailureKind>.Create(string result) => new(result);

    /// <summary>
    /// Parses the specified string into an <see cref="TokenFailureKind"/>.
    /// Throws if the value is invalid.
    /// </summary>
    /// <param name="value">The value to parse.</param>
    /// <returns>The parsed <see cref="TokenFailureKind"/>.</returns>
    public static TokenFailureKind Parse(string value) =>
        StringParsers<TokenFailureKind>.Parse(value);

    /// <summary>
    /// Parses a value to a <see cref="TokenFailureKind"/>. This will return null if the provided string
    /// is null or whitespace. This is a convenience method for when you want to parse a value that may
    /// contain null or whitespace strings.
    /// </summary>
    /// <param name="value">The value to parse.</param>
    /// <returns>The parsed <see cref="TokenFailureKind"/>, or null if <paramref name="value"/> is null or whitespace.</returns>
    /// <exception cref="InvalidOperationException">The value is not null or whitespace and is not valid, for example longer than <see cref="MaxLength"/>.</exception>
    public static TokenFailureKind? ParseOrDefault(string? value) => StringParsers<TokenFailureKind>.ParseOrDefault(value);
}
