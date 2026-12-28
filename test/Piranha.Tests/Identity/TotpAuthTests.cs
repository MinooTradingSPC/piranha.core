/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using Piranha.AspNetCore.Identity;
using Piranha.AspNetCore.Identity.Controllers;
using Piranha.AspNetCore.Identity.Data;
using Piranha.AspNetCore.Identity.Models;
using Piranha.AspNetCore.Identity.Services;
using Piranha.Manager.LocalAuth;
using Xunit;

namespace Piranha.Tests.Identity;

/// <summary>
/// Covers #177's "TOTP enrollment and verification", "TOTP failed attempt
/// throttling", and "authentication method revocation" coverage. Uses the
/// real Otp.NET algorithm throughout - there's nothing to fake here, only
/// WebAuthn needs that.
/// </summary>
public class TotpAuthTests : IdentityAuthTestBase
{
    private const string Password = "Correct-Horse-1!";

    public TotpAuthTests() : base(services => services.AddSingleton<IEmailSender, FakeEmailSender>())
    {
    }

    [Theory]
    [InlineData("password")]
    [InlineData("email-otp")]
    public async Task FirstStep_DoesNotSignInUntilTheCodeIsAccepted(string method)
    {
        var email = $"totp-{method}@example.com";
        var user = await CreateUserAsync(email, Password);
        var secret = await EnrollAndConfirmAsync(user);

        using var scope = Provider.CreateScope();
        var (controller, first) = await FirstStepAsync(scope.ServiceProvider, user, method);

        Assert.True(first.RequiresTwoFactor);
        Assert.False(first.Succeeded);
        Assert.False(HasSession(controller.HttpContext));

        using var next = Provider.CreateScope();
        controller = NextAuthController(next.ServiceProvider, controller);
        var second = await controller.Verify(new AuthVerifyRequest
        {
            Method = "totp",
            Code = NextCode(secret)
        }, "/protected");

        Assert.True(second.Succeeded);
        Assert.Equal("/manager/login/auth?returnUrl=%2Fprotected", second.ReturnUrl);
        Assert.True(HasSession(controller.HttpContext));
    }

    [Fact]
    public async Task Code_WithoutAFirstStep_IsRejected()
    {
        const string email = "totp-alone@example.com";
        var user = await CreateUserAsync(email, Password);
        var secret = await EnrollAndConfirmAsync(user);
        var flowToken = (await GetOptionsAsync(email)).Token;

        using var scope = Provider.CreateScope();
        var controller = CreateAuthController(scope.ServiceProvider);
        var result = await controller.Verify(new AuthVerifyRequest
        {
            Token = flowToken,
            Method = "totp",
            Code = NextCode(secret)
        });

        Assert.False(result.Succeeded);
        Assert.False(HasSession(controller.HttpContext));
    }

    [Fact]
    public async Task FormSignIn_RequiresTheCode()
    {
        const string email = "totp-form@example.com";
        var user = await CreateUserAsync(email, Password);
        var secret = await EnrollAndConfirmAsync(user);

        using var scope = Provider.CreateScope();
        var first = NewHttpContext(scope.ServiceProvider);
        var security = ActivatorUtilities.CreateInstance<IdentitySecurity>(scope.ServiceProvider);

        Assert.Equal(LoginResult.RequiresTwoFactor, await security.SignIn(first, email, Password));
        Assert.False(HasSession(first));

        using var next = Provider.CreateScope();
        var second = NextRequest(next.ServiceProvider, first);
        security = ActivatorUtilities.CreateInstance<IdentitySecurity>(next.ServiceProvider);
        Assert.True(await security.IsTwoFactorPending(second));
        Assert.Equal(LoginResult.Failed, await security.SignInTwoFactor(second, "000000"));
        Assert.Equal(LoginResult.Succeeded, await security.SignInTwoFactor(second, NextCode(secret)));
        Assert.True(HasSession(second));
    }

    [Fact]
    public async Task PasswordChange_VoidsAPendingSecondStep()
    {
        const string email = "totp-stamp@example.com";
        var user = await CreateUserAsync(email, Password);
        await EnrollAndConfirmAsync(user);

        using var scope = Provider.CreateScope();
        var (controller, _) = await FirstStepAsync(scope.ServiceProvider, user, "password");

        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        await userManager.UpdateSecurityStampAsync(await userManager.FindByEmailAsync(email));

        using var next = Provider.CreateScope();
        NextRequest(next.ServiceProvider, controller.HttpContext);
        Assert.False(await next.ServiceProvider.GetRequiredService<ITwoFactorSignIn>().IsPendingAsync());
    }

    [Fact]
    public async Task CorrectPasswordBetweenWrongCodes_StillLocksTheAccount()
    {
        const string email = "totp-interleaved@example.com";
        var user = await CreateUserAsync(email, Password);
        await EnrollAndConfirmAsync(user);

        for (var i = 0; i < MaxFailedAccessAttempts; i++)
        {
            using var scope = Provider.CreateScope();
            var (controller, first) = await FirstStepAsync(scope.ServiceProvider, user, "password");
            Assert.True(first.RequiresTwoFactor);

            using var next = Provider.CreateScope();
            controller = NextAuthController(next.ServiceProvider, controller);
            await controller.Verify(new AuthVerifyRequest { Method = "totp", Code = "000000" });
        }

        using var lockoutScope = Provider.CreateScope();
        var userManager = lockoutScope.ServiceProvider.GetRequiredService<UserManager<User>>();

        Assert.True(await userManager.IsLockedOutAsync(await userManager.FindByEmailAsync(email)));
    }

    private async Task<(PasskeyAuthController, AuthVerifyResponse)> FirstStepAsync(IServiceProvider provider,
        User user, string method)
    {
        var flowToken = (await GetOptionsAsync(user.Email)).Token;
        var controller = CreateAuthController(provider);
        var request = new AuthVerifyRequest { Token = flowToken, Method = method, Password = Password };

        if (method == "email-otp")
        {
            await controller.RequestEmailOtp(new EmailOtpRequestRequest { Token = flowToken });
            request.Code = ((FakeEmailSender)Provider.GetRequiredService<IEmailSender>()).GetLastCode();
        }

        return (controller, await controller.Verify(request));
    }

    private static bool HasSession(HttpContext context) =>
        context.Response.Headers.SetCookie.Any(c => c.StartsWith(".AspNetCore.Identity.Application="));

    // Confirmation already used the current time step.
    private static string NextCode(string secret) =>
        new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(DateTime.UtcNow.AddSeconds(30));

    [Fact]
    public async Task ConfirmEnrollment_WithWrongCode_Fails()
    {
        const string email = "totp-wrong-confirm-code@example.com";
        var user = await CreateUserAsync(email, "Correct-Horse-1!");

        using var scope = Provider.CreateScope();
        var controller = await CreateTotpControllerAsync(scope.ServiceProvider, user);

        var beginResult = (OkObjectResult)await controller.BeginEnrollment(new BeginTotpEnrollmentRequest());
        var enrollment = Assert.IsType<TotpEnrollment>(beginResult.Value);

        var confirmResult = await controller.ConfirmEnrollment(new ConfirmTotpEnrollmentRequest
        {
            Token = enrollment.Token,
            Code = "000000"
        });

        Assert.IsType<BadRequestObjectResult>(confirmResult);

        var status = Assert.IsType<TotpStatus>(((OkObjectResult)await controller.Status()).Value);
        Assert.False(status.Enrolled);
    }

    [Fact]
    public async Task VerifyWithSameCodeTwice_SecondAttemptFails()
    {
        const string email = "totp-replay@example.com";
        var user = await CreateUserAsync(email, "Correct-Horse-1!");

        var secret = await EnrollAndConfirmAsync(user);

        // Confirmation itself already consumed the *current* time step, so
        // a code for "now" would spuriously fail here too (not because of
        // replay protection, but because it's the same step confirmation
        // just used). Use the next step instead - VerificationWindow(1,1)
        // still accepts it as a candidate right now, so this deterministically
        // tests "a fresh code works once, then replaying it fails" without
        // racing the 30-second window confirmation already used.
        var code = new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(DateTime.UtcNow.AddSeconds(30));

        using var scope = Provider.CreateScope();
        var totpService = scope.ServiceProvider.GetRequiredService<ITotpService>();

        Assert.True(await totpService.VerifyCodeAsync(user.Id, code));
        // Replaying the exact same code must not work a second time.
        Assert.False(await totpService.VerifyCodeAsync(user.Id, code));
    }

    [Fact]
    public async Task ConfirmationCode_CannotBeReplayedForSignIn()
    {
        const string email = "totp-confirmation-replay@example.com";
        var user = await CreateUserAsync(email, "Correct-Horse-1!");

        string codeUsedToConfirm;
        using (var scope = Provider.CreateScope())
        {
            var controller = await CreateTotpControllerAsync(scope.ServiceProvider, user);

            var beginResult = (OkObjectResult)await controller.BeginEnrollment(new BeginTotpEnrollmentRequest());
            var enrollment = Assert.IsType<TotpEnrollment>(beginResult.Value);

            codeUsedToConfirm = new Totp(Base32Encoding.ToBytes(enrollment.Secret)).ComputeTotp();

            var confirmResult = await controller.ConfirmEnrollment(new ConfirmTotpEnrollmentRequest
            {
                Token = enrollment.Token,
                Code = codeUsedToConfirm
            });
            Assert.IsType<OkObjectResult>(confirmResult);
        }

        using var verifyScope = Provider.CreateScope();
        var totpService = verifyScope.ServiceProvider.GetRequiredService<ITotpService>();

        // The exact code that confirmed enrollment must not also work to
        // sign in - confirmation itself counts as the code's one use.
        Assert.False(await totpService.VerifyCodeAsync(user.Id, codeUsedToConfirm));
    }

    [Fact]
    public async Task RevokedTotp_IsNoLongerAskedFor()
    {
        const string email = "totp-revoked@example.com";
        var user = await CreateUserAsync(email, Password);

        await EnrollAndConfirmAsync(user);

        using (var scope = Provider.CreateScope())
        {
            var controller = await CreateTotpControllerAsync(scope.ServiceProvider, user);

            var wrongPasswordResult = await controller.Revoke(new RevokeTotpRequest { Password = "nope" });
            Assert.IsType<BadRequestObjectResult>(wrongPasswordResult);

            var revokeResult = await controller.Revoke(new RevokeTotpRequest { Password = Password });
            Assert.IsType<OkResult>(revokeResult);
        }

        using var authScope = Provider.CreateScope();
        var (authController, result) = await FirstStepAsync(authScope.ServiceProvider, user, "password");

        // With the authenticator gone the password is enough again.
        Assert.False(result.RequiresTwoFactor);
        Assert.True(result.Succeeded);
        Assert.True(HasSession(authController.HttpContext));
    }

    /// <summary>
    /// Runs a full enrollment ceremony through the real self-service
    /// controller and returns the confirmed secret (for computing codes).
    /// </summary>
    private async Task<string> EnrollAndConfirmAsync(User user)
    {
        using var scope = Provider.CreateScope();
        var controller = await CreateTotpControllerAsync(scope.ServiceProvider, user);

        var beginResult = (OkObjectResult)await controller.BeginEnrollment(new BeginTotpEnrollmentRequest());
        var enrollment = Assert.IsType<TotpEnrollment>(beginResult.Value);

        var code = new Totp(Base32Encoding.ToBytes(enrollment.Secret)).ComputeTotp();
        var confirmResult = await controller.ConfirmEnrollment(new ConfirmTotpEnrollmentRequest
        {
            Token = enrollment.Token,
            Code = code
        });
        Assert.IsType<OkObjectResult>(confirmResult);

        return enrollment.Secret;
    }

    [Theory]
    [InlineData(null, "Piranha Manager")]
    [InlineData("  ", "Piranha Manager")]
    [InlineData("News: Today", "News  Today")]
    [InlineData("0123456789012345678901234567890123456789-cut", "0123456789012345678901234567890123456789")]
    public async Task BeginEnrollment_FormatsTheIssuer(string title, string expected)
    {
        var user = await CreateUserAsync($"totp-issuer-{Guid.NewGuid():N}@example.com", "Correct-Horse-1!");

        using var scope = Provider.CreateScope();
        var enrollment = scope.ServiceProvider.GetRequiredService<ITotpService>().BeginEnrollment(user, title);

        Assert.Contains($"issuer={Uri.EscapeDataString(expected)}", enrollment.ProvisioningUri);
    }

    [Fact]
    public async Task Administrator_CanSetUpAndRemoveAnotherUsersAuthenticator()
    {
        var admin = await CreateUserAsync("totp-admin@example.com", "Admin-Horse-1!");
        var user = await CreateUserAsync("totp-managed@example.com", "Correct-Horse-1!");

        using var scope = Provider.CreateScope();
        var controller = await CreateTotpControllerAsync(scope.ServiceProvider, admin);

        var begin = Assert.IsType<OkObjectResult>(await controller.BeginUserEnrollment(user.Id,
            new BeginTotpEnrollmentRequest { Password = "Admin-Horse-1!" }));
        var enrollment = Assert.IsType<TotpEnrollment>(begin.Value);

        Assert.IsType<OkObjectResult>(await controller.ConfirmUserEnrollment(user.Id, new ConfirmTotpEnrollmentRequest
        {
            Token = enrollment.Token,
            Code = new Totp(Base32Encoding.ToBytes(enrollment.Secret)).ComputeTotp()
        }));

        var totp = scope.ServiceProvider.GetRequiredService<ITotpService>();
        Assert.True((await totp.GetStatusAsync(user.Id)).Enrolled);
        Assert.False((await totp.GetStatusAsync(admin.Id)).Enrolled);

        Assert.IsType<OkResult>(await controller.RevokeUser(user.Id,
            new RevokeTotpRequest { Password = "Admin-Horse-1!" }));
        Assert.False((await totp.GetStatusAsync(user.Id)).Enrolled);
    }

    [Fact]
    public async Task Administrator_NeedsOwnPasswordToChangeAnotherUsersAuthenticator()
    {
        var admin = await CreateUserAsync("totp-admin-wrong@example.com", "Admin-Horse-1!");
        var user = await CreateUserAsync("totp-managed-wrong@example.com", "Correct-Horse-1!");
        await EnrollAndConfirmAsync(user);

        using var scope = Provider.CreateScope();
        var controller = await CreateTotpControllerAsync(scope.ServiceProvider, admin);

        // The target user's password is not accepted either.
        Assert.IsType<BadRequestObjectResult>(await controller.BeginUserEnrollment(user.Id,
            new BeginTotpEnrollmentRequest { Password = "Correct-Horse-1!" }));
        Assert.IsType<BadRequestObjectResult>(await controller.RevokeUser(user.Id, new RevokeTotpRequest()));

        var totp = scope.ServiceProvider.GetRequiredService<ITotpService>();
        Assert.True((await totp.GetStatusAsync(user.Id)).Enrolled);
    }
}
