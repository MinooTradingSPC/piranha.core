/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Piranha.AspNetCore.Identity.Data;
using Piranha.Manager.LocalAuth;

namespace Piranha.AspNetCore.Identity.Services;

/// <summary>
/// Default implementation of <see cref="ITwoFactorSignIn"/>, keeping the
/// pending user in Identity's two factor cookie.
/// </summary>
public sealed class TwoFactorSignIn : ITwoFactorSignIn
{
    private const string Method = "totp";
    private const string StampClaim = "Piranha.SecurityStamp";

    private readonly UserManager<User> _userManager;
    private readonly SignInManager<User> _signInManager;
    private readonly ITotpService _totp;
    private readonly AuthRateLimiters _rateLimiters;
    private readonly ISecurityAuditLogger _auditLogger;
    private readonly IHttpContextAccessor _context;

    /// <summary>
    /// Default constructor.
    /// </summary>
    public TwoFactorSignIn(UserManager<User> userManager, SignInManager<User> signInManager, ITotpService totp,
        AuthRateLimiters rateLimiters, ISecurityAuditLogger auditLogger, IHttpContextAccessor context)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _totp = totp;
        _rateLimiters = rateLimiters;
        _auditLogger = auditLogger;
        _context = context;
    }

    /// <inheritdoc />
    public async Task<bool> IsRequiredAsync(User user)
    {
        return (await _totp.GetStatusAsync(user.Id)).Enrolled;
    }

    /// <inheritdoc />
    public async Task<LoginResult> CheckPasswordAsync(User user, string password)
    {
        if (await _userManager.IsLockedOutAsync(user))
        {
            _auditLogger.LogEvent(SecurityAuditEvent.LoginFailed, "password", SecurityAuditResult.Locked, user.Id);
            return LoginResult.Locked;
        }

        // Not SignInManager.CheckPasswordSignInAsync: it clears the failed
        // attempts on a correct password, which would let someone who knows
        // the password guess codes without ever locking the account.
        if (!await _signInManager.CanSignInAsync(user) || string.IsNullOrEmpty(password) ||
            !await _userManager.CheckPasswordAsync(user, password))
        {
            return await FailAsync(user, "password");
        }

        await BeginAsync(user);

        return LoginResult.RequiresTwoFactor;
    }

    /// <inheritdoc />
    public async Task BeginAsync(User user)
    {
        var identity = new ClaimsIdentity(IdentityConstants.TwoFactorUserIdScheme);
        identity.AddClaim(new Claim(ClaimTypes.Name, user.Id.ToString()));
        identity.AddClaim(new Claim(StampClaim, await _userManager.GetSecurityStampAsync(user)));

        await _context.HttpContext.SignInAsync(IdentityConstants.TwoFactorUserIdScheme, new ClaimsPrincipal(identity));
    }

    /// <inheritdoc />
    public async Task<bool> IsPendingAsync()
    {
        return await GetPendingUserAsync() != null;
    }

    /// <inheritdoc />
    public async Task<LoginResult> CompleteAsync(string code)
    {
        var user = await GetPendingUserAsync();
        if (user == null || !await _signInManager.CanSignInAsync(user))
        {
            return LoginResult.Failed;
        }

        if (await _userManager.IsLockedOutAsync(user))
        {
            _auditLogger.LogEvent(SecurityAuditEvent.LoginFailed, Method, SecurityAuditResult.Locked, user.Id);
            return LoginResult.Locked;
        }

        using var lease = _rateLimiters.AuthVerifyByEmail.AttemptAcquire($"2fa:{user.Id}");
        if (!lease.IsAcquired)
        {
            _auditLogger.LogEvent(SecurityAuditEvent.SuspiciousRepeatedAttempts, Method,
                SecurityAuditResult.RateLimited, user.Id);
            return LoginResult.Failed;
        }

        if (!await _totp.VerifyCodeAsync(user.Id, code))
        {
            return await FailAsync(user, Method);
        }

        await _userManager.ResetAccessFailedCountAsync(user);
        await _context.HttpContext.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
        await _signInManager.SignInAsync(user, isPersistent: false);
        _auditLogger.LogEvent(SecurityAuditEvent.LoginSucceeded, Method, SecurityAuditResult.Success, user.Id);

        return LoginResult.Succeeded;
    }

    private async Task<User> GetPendingUserAsync()
    {
        var result = await _context.HttpContext.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme);
        var id = result.Principal?.FindFirstValue(ClaimTypes.Name);
        if (id == null)
        {
            return null;
        }

        var user = await _userManager.FindByIdAsync(id);

        // A password change or similar since the first step voids it.
        return user != null && result.Principal.FindFirstValue(StampClaim) == await _userManager.GetSecurityStampAsync(user)
            ? user
            : null;
    }

    private async Task<LoginResult> FailAsync(User user, string method)
    {
        _auditLogger.LogEvent(SecurityAuditEvent.LoginFailed, method, SecurityAuditResult.Failure, user.Id);

        // A limit of zero means the host has turned lockout off.
        if (_userManager.Options.Lockout.MaxFailedAccessAttempts > 0)
        {
            await _userManager.AccessFailedAsync(user);
            if (await _userManager.IsLockedOutAsync(user))
            {
                _auditLogger.LogEvent(SecurityAuditEvent.LockoutTriggered, method, SecurityAuditResult.Locked, user.Id);
                return LoginResult.Locked;
            }
        }

        return LoginResult.Failed;
    }
}
