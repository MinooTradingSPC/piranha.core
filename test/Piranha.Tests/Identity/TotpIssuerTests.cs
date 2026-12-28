/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Piranha.AspNetCore.Identity.Models;
using Piranha.AspNetCore.Identity.Services;
using Piranha.Models;
using Piranha.Services;
using Xunit;

namespace Piranha.Tests.Identity;

/// <summary>
/// Covers naming the authenticator entry after the site, through the
/// controller's site lookup.
/// </summary>
public class TotpIssuerTests : IdentityAuthTestBase
{
    private const string Password = "Correct-Horse-1!";

    public TotpIssuerTests() : base(services => services.AddSingleton(FakeApi()))
    {
    }

    [Theory]
    [InlineData("shop.example.com", "Shop")]
    [InlineData("unknown.example.com", "Main")]
    [InlineData("new.example.com", "Piranha Manager")]
    public async Task Enrollment_IsNamedAfterTheSite(string host, string expected)
    {
        var admin = await CreateUserAsync($"issuer-admin-{host}@example.com", Password);
        var user = await CreateUserAsync($"issuer-user-{host}@example.com", Password);

        using var scope = Provider.CreateScope();
        var controller = await CreateTotpControllerAsync(scope.ServiceProvider, admin);
        controller.HttpContext.Request.Host = new HostString(host);

        var own = await controller.BeginEnrollment(new BeginTotpEnrollmentRequest());
        var managed = await controller.BeginUserEnrollment(user.Id,
            new BeginTotpEnrollmentRequest { Password = Password });

        foreach (var result in new[] { own, managed })
        {
            var enrollment = Assert.IsType<TotpEnrollment>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.Contains($"issuer={Uri.EscapeDataString(expected)}", enrollment.ProvisioningUri);
        }
    }

    private static IApi FakeApi()
    {
        var sites = Fake<ISiteService>((method, args) => Task.FromResult(method switch
        {
            nameof(ISiteService.GetByHostnameAsync) => (string)args[0] switch
            {
                "shop.example.com" => new Site { Title = "Shop" },
                "new.example.com" => new Site { Title = "Default Site" },
                _ => null
            },
            nameof(ISiteService.GetDefaultAsync) => new Site { Title = "Main" },
            _ => throw new NotSupportedException(method)
        }));

        return Fake<IApi>((method, _) => method == "get_Sites" ? sites : throw new NotSupportedException(method));
    }

    private static T Fake<T>(Func<string, object[], object> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FakeProxy>();
        ((FakeProxy)(object)proxy).Handler = handler;

        return proxy;
    }

    public class FakeProxy : DispatchProxy
    {
        public Func<string, object[], object> Handler { get; set; }

        protected override object Invoke(MethodInfo targetMethod, object[] args) =>
            Handler(targetMethod.Name, args);
    }
}
