// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Duende.AccessTokenManagement;

using Duende.IdentityModel.Client;

namespace WorkerService;

public class WorkerManual : BackgroundService
{
    private readonly ILogger<WorkerManual> _logger;
    private readonly IHttpClientFactory _clientFactory;
    private readonly IClientCredentialsTokenManager _tokenManagementService;

    public WorkerManual(ILogger<WorkerManual> logger, IHttpClientFactory factory, IClientCredentialsTokenManager tokenManagementService)
    {
        _logger = logger;
        _clientFactory = factory;
        _tokenManagementService = tokenManagementService;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(3000, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            Console.WriteLine("\n\n");
            _logger.LogInformation("WorkerManual running at: {time}", DateTimeOffset.Now);

            var client = _clientFactory.CreateClient();
            client.BaseAddress = new Uri("https://demo.duendesoftware.com/api/");

            TokenResult<ClientCredentialsToken>? result = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                if (attempt > 1)
                {
                    await Task.Delay((attempt - 1) * 1000, stoppingToken);
                }

                result = await _tokenManagementService.GetAccessTokenAsync(ClientCredentialsClientName.Parse("demo"), ct: stoppingToken);
                if (result.Succeeded || !IsTransient(result.FailedResult))
                {
                    break;
                }
            }

            if (!result!.Succeeded)
            {
                _logger.LogError("Could not get a token: {kind} {statusCode} {error}",
                    result.FailedResult.Kind, result.FailedResult.StatusCode, result.FailedResult.OAuthError);
            }
            else
            {
                client.SetBearerToken(result.Token.AccessToken.ToString());

                var response = await client.GetAsync("test", stoppingToken);

                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadAsStringAsync(stoppingToken);
                    _logger.LogInformation("API response: {response}", content);
                }
                else
                {
                    _logger.LogError("API returned: {statusCode}", response.StatusCode);
                }
            }

            await Task.Delay(6000, stoppingToken);
        }
    }

    private static bool IsTransient(FailedResult failure)
    {
        if (failure.Kind == TokenFailureKind.NoResponse)
        {
            return true;
        }

        if (failure.Kind == TokenFailureKind.ErrorResponse)
        {
            var status = (int?)failure.StatusCode;
            return status is 408 or 429 or >= 500 and <= 599
                // Only DPoP clients get use_dpop_nonce. Each attempt is challenged again and retried once with the server's current nonce, so a later attempt can succeed.
                || status == 400 && failure.OAuthError == "use_dpop_nonce";
        }

        return false;
    }
}
