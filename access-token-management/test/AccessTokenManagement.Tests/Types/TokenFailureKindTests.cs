// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Net;
using System.Text.Json;

namespace Duende.AccessTokenManagement.Types;

public class TokenFailureKindTests
{
    [Fact]
    public void Custom_value_should_equal_another_parse_of_the_same_string()
    {
        var kind = TokenFailureKind.Parse("my_custom_kind");

        kind.ToString().ShouldBe("my_custom_kind");
        kind.ShouldBe(TokenFailureKind.Parse("my_custom_kind"));
    }

    [Theory]
    [MemberData(nameof(WellKnownKinds))]
    public void Well_known_value_should_equal_parse_of_its_string(string value, TokenFailureKind kind)
    {
        kind.ToString().ShouldBe(value, "callers compare against the documented string");
        TokenFailureKind.Parse(value).ShouldBe(kind, "parsing the documented string gives the well-known value");
    }

    [Fact]
    public void Empty_value_should_be_rejected()
    {
        var success = TokenFailureKind.TryParse("", out var result, out var errors);

        success.ShouldBeFalse();
        result.ShouldBeNull();
        errors.ShouldBe(["The string cannot be null or empty."]);
    }

    [Fact]
    public void Over_length_value_should_be_rejected()
    {
        var success = TokenFailureKind.TryParse(new string('a', TokenFailureKind.MaxLength + 1), out var result, out var errors);

        success.ShouldBeFalse();
        result.ShouldBeNull();
        errors.ShouldBe([$"The string exceeds maximum length {TokenFailureKind.MaxLength}."]);
    }

    [Fact]
    public void Failed_result_kind_should_serialize_as_its_string_value()
    {
        var failure = new FailedResult("Connection refused", "unknown") { Kind = TokenFailureKind.NoResponse };

        var json = JsonSerializer.Serialize(failure, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        json.ShouldBe("""{"error":"Connection refused","errorDescription":"unknown","statusCode":null,"kind":"no_response","oAuthError":null}""");
    }

    [Fact]
    public void Failed_result_kind_should_deserialize_from_its_string_value()
    {
        var json = """{"error":"Service Unavailable","errorDescription":"unknown","statusCode":503,"kind":"error_response","oAuthError":"temporarily_unavailable"}""";

        var failure = JsonSerializer.Deserialize<FailedResult>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        failure.ShouldBe(new FailedResult("Service Unavailable", "unknown")
        {
            StatusCode = HttpStatusCode.ServiceUnavailable,
            Kind = TokenFailureKind.ErrorResponse,
            OAuthError = "temporarily_unavailable"
        });
    }

    public static TheoryData<string, TokenFailureKind> WellKnownKinds => new()
    {
        { "not_requested", TokenFailureKind.NotRequested },
        { "no_response", TokenFailureKind.NoResponse },
        { "error_response", TokenFailureKind.ErrorResponse }
    };
}
