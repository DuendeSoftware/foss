// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Buffers;
using System.Security.Claims;
using System.Text.Json;
using Duende.AspNetCore.Authentication.OAuth2Introspection.Infrastructure;
using Duende.AspNetCore.Authentication.OAuth2Introspection.Util;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace Duende.AspNetCore.Authentication.OAuth2Introspection;

public static class Unit
{
    [Theory]
    [InlineData(null, new string[] { })]
    [InlineData(null, new string[] { "Basic XYZ" })]
    [InlineData(null, new string[] { "Basic XYZ", "Bearer ABC" })]
    [InlineData("ABC", new string[] { "Bearer ABC" })]
    [InlineData("ABC", new string[] { "Bearer  ABC " })]
    [InlineData("ABC", new string[] { "Bearer ABC", "Basic XYZ" })]
    [InlineData("ABC", new string[] { "Bearer ABC", "Bearer DEF" })]
    [InlineData("ABC", new string[] { "Bearer    ABC", "Bearer DEF" })]
    [InlineData("ABC", new string[] { "Bearer ABC   ", "Bearer DEF" })]
    public static void Token_From_Header(string expected, string[] headerValues)
    {
        var request = new MockHttpRequest();
        request.Headers.Append("Authorization", new Microsoft.Extensions.Primitives.StringValues(headerValues));

        var actual = TokenRetrieval.FromAuthorizationHeader()(request);
        actual.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, "?a=1")]
    [InlineData("", "?access_token=")]
    [InlineData("", "?access_token&access_token")]
    [InlineData("xyz", "?access_token=xyz")]
    [InlineData("xyz", "?a=1&access_token=xyz")]
    [InlineData("abc", "?access_token=abc&access_token=xyz")]
    public static void Token_From_Query(string expected, string queryString)
    {
        var request = new MockHttpRequest
        {
            Query = new QueryCollection(QueryHelpers.ParseQuery(queryString))
        };

        var actual = TokenRetrieval.FromQueryString()(request);
        actual.ShouldBe(expected);
    }

#pragma warning disable CS0618
    [Fact]
    public static void ClaimConverter_Round_Trip_Keeps_All_Claim_Properties()
    {
        var options = new JsonSerializerOptions { Converters = { new ClaimConverter() } };
        var claim = new Claim("cnf", "{\"x5t#S256\":\"thumbprint\"}", "JSON", "https://authority.com", "https://original.com");

        var json = JsonSerializer.Serialize(claim, options);
        var actual = JsonSerializer.Deserialize<Claim>(json, options)!;

        (actual.Type, actual.Value, actual.ValueType, actual.Issuer, actual.OriginalIssuer)
            .ShouldBe(("cnf", "{\"x5t#S256\":\"thumbprint\"}", "JSON", "https://authority.com", "https://original.com"));
    }
#pragma warning restore CS0618

    [Fact]
    public static void Cached_Claims_Without_Issuer_And_ValueType_Load_With_Claim_Defaults()
    {
        var services = new ServiceCollection();
        services.AddAuthentication().AddOAuth2Introspection(_ => { });
        using var provider = services.BuildServiceProvider();
        var serializer = provider.GetRequiredService<IHybridCacheSerializer<IEnumerable<Claim>>>();

        var claims = serializer.Deserialize(new ReadOnlySequence<byte>("""[{"Type":"sub","Value":"alice"}]"""u8.ToArray()));

        claims.Select(c => (c.Type, c.Value, c.ValueType, c.Issuer, c.OriginalIssuer))
            .ShouldBe([("sub", "alice", ClaimValueTypes.String, ClaimsIdentity.DefaultIssuer, ClaimsIdentity.DefaultIssuer)]);
    }
}
