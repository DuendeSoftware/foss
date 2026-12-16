// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Net;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient.Results;
using Microsoft.Extensions.Time.Testing;

namespace Duende.IdentityModel.OidcClient;

public class RefreshTokenDelegatingHandlerExpiryTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private static readonly TimeSpan WaitUntilExpired = TimeSpan.FromMilliseconds(1200);

    [Fact]
    public async Task When_api_answers_401_then_handler_refreshes_and_retries()
    {
        var idp = new FakeIdp(TimeProvider.System, expiresIn: 0);
        var api = new FakeApi(idp);
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(idp, null, idp.InitialRefreshToken, innerHandler: api));

        (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        idp.RevokeAllAccessTokens();

        (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        idp.RefreshCount.ShouldBe(2);
    }

    [Fact]
    public async Task When_token_endpoint_omits_expires_in_then_handler_does_not_refresh_before_each_request()
    {
        var idp = new FakeIdp(TimeProvider.System, expiresIn: 0);
        var api = new FakeApi(idp);
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(idp, null, idp.InitialRefreshToken, innerHandler: api));

        for (var i = 0; i < 5; i++)
        {
            (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        idp.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task When_refreshed_access_token_has_expired_then_handler_refreshes_before_sending_request()
    {
        var idp = new FakeIdp(TimeProvider.System, expiresIn: 1);
        var api = new FakeApi(idp);
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(idp, null, idp.InitialRefreshToken, innerHandler: api));
        (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await Task.Delay(WaitUntilExpired, _ct);
        var response = await client.GetAsync("http://api/", _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        api.UnauthorizedCount.ShouldBe(0);
        idp.RefreshCount.ShouldBe(2);
    }

    [Fact]
    public async Task When_refreshed_access_token_has_expired_and_request_content_cannot_be_replayed_then_request_succeeds()
    {
        var idp = new FakeIdp(TimeProvider.System, expiresIn: 1);
        var api = new FakeApi(idp);
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(idp, null, idp.InitialRefreshToken, innerHandler: api));
        (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await Task.Delay(WaitUntilExpired, _ct);
        var content = new StreamContent(new NonSeekableStream(new byte[] { 1, 2, 3 }));
        var response = await client.PostAsync("http://api/", content, _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_concurrent_requests_find_the_access_token_expired_then_handler_refreshes_once()
    {
        var idp = new FakeIdp(TimeProvider.System, expiresIn: 1);
        var api = new FakeApi(idp);
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(idp, null, idp.InitialRefreshToken, innerHandler: api));
        (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await Task.Delay(WaitUntilExpired, _ct);
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.GetAsync("http://api/", _ct)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        idp.RefreshCount.ShouldBe(2);
    }

    [Fact]
    public async Task When_access_token_from_login_has_not_reached_its_refresh_time_then_handler_sends_it_without_refreshing()
    {
        var time = new FakeTimeProvider();
        var idp = new FakeIdp(time, expiresIn: 3600);
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time));

        time.Advance(TimeSpan.FromSeconds(3569));
        var response = await client.GetAsync("http://api/", _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        idp.RefreshCount.ShouldBe(0);
    }

    [Fact]
    public async Task When_access_token_from_login_expires_within_30_seconds_then_handler_refreshes_before_sending_request()
    {
        var time = new FakeTimeProvider();
        var idp = new FakeIdp(time, expiresIn: 3600);
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time));

        time.Advance(TimeSpan.FromSeconds(3570));
        var response = await client.GetAsync("http://api/", _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        idp.RefreshCount.ShouldBe(1);
        api.UnauthorizedCount.ShouldBe(0);
    }

    [Fact]
    public async Task When_refresh_before_expiry_fails_then_request_is_sent_with_current_token_and_token_endpoint_is_called_once()
    {
        var time = new FakeTimeProvider();
        var idp = new FakeIdp(time, expiresIn: 3600, failRefresh: true);
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time));

        time.Advance(TimeSpan.FromSeconds(3600));
        var response = await client.GetAsync("http://api/", _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        idp.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task When_concurrent_requests_get_401_for_the_same_access_token_then_handler_refreshes_once()
    {
        var idp = new FakeIdp(TimeProvider.System, expiresIn: 0);
        var api = new FakeApi(idp);
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(idp, null, idp.InitialRefreshToken, innerHandler: api));
        (await client.GetAsync("http://api/", _ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        idp.RevokeAllAccessTokens();
        api.HoldResponsesUntil(6);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.GetAsync("http://api/", _ct)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        api.UnauthorizedCount.ShouldBe(5);
        idp.RefreshCount.ShouldBe(2);
    }

    [Fact]
    public async Task When_concurrent_requests_get_401_and_the_new_access_token_is_already_due_for_refresh_then_handler_refreshes_once()
    {
        var time = new FakeTimeProvider();
        var idp = new FakeIdp(time, expiresIn: 10) { OnRefresh = () => time.Advance(TimeSpan.FromSeconds(6)) };
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time));
        idp.RevokeAllAccessTokens();
        api.HoldResponsesUntil(5);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.GetAsync("http://api/", _ct)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        idp.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task When_token_endpoint_times_out_before_expiry_then_request_is_sent_with_current_token()
    {
        var time = new FakeTimeProvider();
        var idp = new FakeIdp(time, expiresIn: 3600)
        {
            RefreshThrows = _ => new TaskCanceledException("timeout", new TimeoutException())
        };
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time));

        time.Advance(TimeSpan.FromSeconds(3580));
        var response = await client.GetAsync("http://api/", _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        idp.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task When_caller_cancels_during_refresh_before_expiry_then_request_is_cancelled()
    {
        var time = new FakeTimeProvider();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var idp = new FakeIdp(time, expiresIn: 3600)
        {
            RefreshThrows = ct =>
            {
                cts.Cancel();
                return new OperationCanceledException(ct);
            }
        };
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time));

        time.Advance(TimeSpan.FromSeconds(3580));

        await Should.ThrowAsync<OperationCanceledException>(() => client.GetAsync("http://api/", cts.Token));
    }

    [Fact]
    public async Task When_discovery_document_cannot_be_loaded_before_expiry_then_request_is_sent_with_current_token()
    {
        var response = await SendNearExpiryWithRealOidcClient(new OidcClientOptions
        {
            ClientId = "client",
            Authority = "https://idp",
            BackchannelHandler = new StatusHandler(HttpStatusCode.ServiceUnavailable)
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_refresh_configuration_is_invalid_then_refresh_before_expiry_throws()
    {
        var send = () => SendNearExpiryWithRealOidcClient(new OidcClientOptions
        {
            ClientId = "client",
            ProviderInformation = new ProviderInformation { IssuerName = "https://idp", AuthorizeEndpoint = "https://idp/authorize" }
        });

        await Should.ThrowAsync<InvalidOperationException>(send);
    }

    [Fact]
    public async Task When_discovery_document_requires_https_then_refresh_before_expiry_throws()
    {
        var send = () => SendNearExpiryWithRealOidcClient(new OidcClientOptions
        {
            ClientId = "client",
            Authority = "http://idp",
            BackchannelHandler = new StatusHandler(HttpStatusCode.OK)
        });

        await Should.ThrowAsync<InvalidOperationException>(send);
    }

    [Fact]
    public async Task When_discovery_document_is_not_found_then_refresh_before_expiry_throws()
    {
        var send = () => SendNearExpiryWithRealOidcClient(new OidcClientOptions
        {
            ClientId = "client",
            Authority = "https://idp",
            BackchannelHandler = new StatusHandler(HttpStatusCode.NotFound)
        });

        await Should.ThrowAsync<InvalidOperationException>(send);
    }

    [Fact]
    public async Task When_discovery_backchannel_fails_with_network_error_then_request_is_sent_with_current_token()
    {
        var response = await SendNearExpiryWithRealOidcClient(new OidcClientOptions
        {
            ClientId = "client",
            Authority = "https://idp",
            BackchannelHandler = new ThrowingHandler(new HttpRequestException("connection refused"))
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_another_request_holds_the_lock_during_a_slow_refresh_before_expiry_then_request_is_sent_with_current_token()
    {
        var time = new FakeTimeProvider();
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var idp = new FakeIdp(time, expiresIn: 3600)
        {
            BeforeRefresh = async () =>
            {
                refreshStarted.TrySetResult();
                await releaseRefresh.Task;
            }
        };
        var api = new FakeApi(idp);
        var loginAccessToken = idp.IssueAccessToken();
        var handler = new RefreshTokenDelegatingHandler(
            idp, loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", api, time)
        {
            Timeout = TimeSpan.FromMilliseconds(100)
        };
        using var client = new HttpClient(handler);
        time.Advance(TimeSpan.FromSeconds(3580));
        var refreshing = client.GetAsync("http://api/", _ct);
        await refreshStarted.Task.WaitAsync(_ct);

        var response = await client.GetAsync("http://api/", _ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        releaseRefresh.SetResult();
        (await refreshing).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<HttpResponseMessage> SendNearExpiryWithRealOidcClient(OidcClientOptions options)
    {
        var time = new FakeTimeProvider();
        var idp = new FakeIdp(time, expiresIn: 3600);
        var loginAccessToken = idp.IssueAccessToken();
        using var client = new HttpClient(new RefreshTokenDelegatingHandler(
            new OidcClient(options), loginAccessToken, 3600, time.GetTimestamp(), idp.InitialRefreshToken, "Bearer", new FakeApi(idp), time));

        time.Advance(TimeSpan.FromSeconds(3580));
        return await client.GetAsync("http://api/", _ct);
    }

    private sealed class StatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }

    internal sealed class FakeIdp : OidcClient
    {
        private readonly TimeProvider _timeProvider;
        private readonly int _expiresIn;
        private readonly ConcurrentDictionary<string, DateTimeOffset> _validAccessTokens = new();
        private readonly object _sync = new();
        private string _currentRefreshToken = "RT-0";
        private int _sequence;
        private int _refreshCount;

        public FakeIdp(TimeProvider timeProvider, int expiresIn, bool failRefresh = false)
            : base(new OidcClientOptions { Authority = "http://idp" })
        {
            _timeProvider = timeProvider;
            _expiresIn = expiresIn;
            FailRefresh = failRefresh;
        }

        public string InitialRefreshToken => "RT-0";
        public int RefreshCount => Volatile.Read(ref _refreshCount);
        public bool FailRefresh { get; set; }
        public Func<CancellationToken, Exception> RefreshThrows { get; set; }
        public Action OnRefresh { get; set; }
        public Func<Task> BeforeRefresh { get; set; }

        public string IssueAccessToken()
        {
            var accessToken = $"AT-{Interlocked.Increment(ref _sequence)}";
            _validAccessTokens[accessToken] = _expiresIn > 0
                ? _timeProvider.GetUtcNow().AddSeconds(_expiresIn)
                : DateTimeOffset.MaxValue;
            return accessToken;
        }

        public bool IsValid(string accessToken) =>
            accessToken != null
            && _validAccessTokens.TryGetValue(accessToken, out var expiresAt)
            && _timeProvider.GetUtcNow() < expiresAt;

        public void RevokeAllAccessTokens() => _validAccessTokens.Clear();

        public override async Task<RefreshTokenResult> RefreshTokenAsync(string refreshToken,
            Parameters backChannelParameters = null,
            string scope = null,
            CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Interlocked.Increment(ref _refreshCount);
            if (RefreshThrows?.Invoke(cancellationToken) is { } exception)
            {
                throw exception;
            }

            OnRefresh?.Invoke();
            if (BeforeRefresh != null)
            {
                await BeforeRefresh();
            }

            lock (_sync)
            {
                if (FailRefresh || refreshToken != _currentRefreshToken)
                {
                    return new RefreshTokenResult { Error = "invalid_grant" };
                }

                _currentRefreshToken = $"RT-{_sequence + 1}";
                return new RefreshTokenResult
                {
                    AccessToken = IssueAccessToken(),
                    RefreshToken = _currentRefreshToken,
                    ExpiresIn = _expiresIn
                };
            }
        }
    }

    internal sealed class FakeApi(FakeIdp idp) : HttpMessageHandler
    {
        private int _unauthorizedCount;
        private int _arrivals;
        private int _holdUntil;
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int UnauthorizedCount => Volatile.Read(ref _unauthorizedCount);

        public void HoldResponsesUntil(int requests) => _holdUntil = requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content != null)
            {
                // SocketsHttpHandler streams the content without buffering it, so a second send has to read it again.
                await request.Content.CopyToAsync(Stream.Null, cancellationToken);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            var valid = idp.IsValid(request.Headers.Authorization?.Parameter);

            var arrival = Interlocked.Increment(ref _arrivals);
            if (arrival <= _holdUntil)
            {
                if (arrival == _holdUntil)
                {
                    _released.SetResult();
                }

                await _released.Task.WaitAsync(cancellationToken);
            }

            if (valid)
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            Interlocked.Increment(ref _unauthorizedCount);
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
