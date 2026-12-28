/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using System.Net;
using System.Net.Http.Json;
using Fido2NetLib;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Piranha.AspNetCore.Identity.Controllers;
using Piranha.AspNetCore.Identity.Data;
using Piranha.AspNetCore.Identity.Models;
using Piranha.AspNetCore.Identity.Services;
using Piranha.AspNetCore.Identity.SQLite;
using Xunit;

namespace Piranha.Tests.Identity;

/// <summary>
/// Sends real requests, as the anti-forgery check is an MVC filter that
/// calling the controller directly wouldn't run.
/// </summary>
public sealed class AuthAntiforgeryTests : IAsyncLifetime
{
    private const string Header = "X-XSRF-TOKEN";

    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"piranha.tests.antiforgery.{Guid.NewGuid():N}.db");
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.AddControllersWithViews()
            .AddApplicationPart(typeof(PasskeyAuthController).Assembly);
        builder.Services.AddAntiforgery(o => o.HeaderName = Header);
        builder.Services.AddDbContext<IdentitySQLiteDb>(o => o.UseSqlite($"Filename={_dbFile}"));
        builder.Services.AddScoped<Piranha.AspNetCore.Identity.IDb, IdentitySQLiteDb>();
        builder.Services.AddIdentity<User, Role>()
            .AddEntityFrameworkStores<IdentitySQLiteDb>()
            .AddDefaultTokenProviders();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<IFido2>(new FakeFido2());
        builder.Services.AddScoped<IPasskeyService, PasskeyService>();
        builder.Services.AddScoped<ITotpService, TotpService>();
        builder.Services.AddScoped<ITwoFactorSignIn, TwoFactorSignIn>();
        builder.Services.AddScoped<IRecoveryService, RecoveryService>();
        builder.Services.AddSingleton<AuthRateLimiters>();
        builder.Services.AddScoped<ISecurityAuditLogger, SecurityAuditLogger>();

        _app = builder.Build();
        _app.MapControllers();
        _app.MapGet("/token", (IAntiforgery antiforgery, HttpContext context) =>
            antiforgery.GetAndStoreTokens(context).RequestToken);

        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IdentitySQLiteDb>().Database.MigrateAsync();
        }
        await _app.StartAsync();

        // The default handler keeps the anti-forgery cookie between requests.
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();

        try
        {
            File.Delete(_dbFile);
        }
        catch (IOException)
        {
            // A locked temp file isn't worth failing the test run over.
        }
    }

    [Theory]
    [InlineData("options")]
    [InlineData("email-otp/request")]
    [InlineData("passkey/assertion-options")]
    [InlineData("verify")]
    public async Task Post_WithoutAToken_IsRejected(string endpoint)
    {
        // With and without the cookie a victim's browser may already hold.
        var withoutCookie = await PostAsync(endpoint, null);
        await _client.GetStringAsync("/token");
        var withCookie = await PostAsync(endpoint, null);
        var withWrongToken = await PostAsync(endpoint, "not-the-token");

        Assert.Equal(HttpStatusCode.BadRequest, withoutCookie.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, withCookie.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, withWrongToken.StatusCode);
    }

    [Fact]
    public async Task Post_WithTheToken_IsAccepted()
    {
        var token = await _client.GetStringAsync("/token");

        var response = await PostAsync("options", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private Task<HttpResponseMessage> PostAsync(string endpoint, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/manager/auth/{endpoint}")
        {
            Content = JsonContent.Create(new AuthOptionsRequest { Email = "someone@example.com" })
        };
        if (token != null)
        {
            request.Headers.Add(Header, token);
        }

        return _client.SendAsync(request);
    }
}
