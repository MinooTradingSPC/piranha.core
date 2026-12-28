/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Piranha.AspNetCore.Identity.Data;
using Piranha.AspNetCore.Identity.Models;
using Piranha.AspNetCore.Identity.Services;
using Piranha.Manager;

namespace Piranha.AspNetCore.Identity.Controllers;

/// <summary>
/// Manager controller for TOTP authenticator-app enrollment. The routes at
/// the root act on the caller's own account. The <c>user/{userId}</c> routes
/// let a user administrator manage another account's authenticator, and
/// require the administrator's own password for every change.
/// </summary>
[Area("Manager")]
[Route("manager/api/totp")]
[Authorize(Policy = Permission.Admin)]
[ApiController]
[AutoValidateAntiforgeryToken]
public sealed class TotpController : Controller
{
    private readonly ITotpService _totp;
    private readonly UserManager<User> _userManager;
    private readonly ISecurityAuditLogger _auditLogger;
    private readonly IApi _api;
    private readonly ILogger<TotpController> _logger;

    /// <summary>
    /// Default constructor.
    /// </summary>
    public TotpController(ITotpService totp, UserManager<User> userManager, ISecurityAuditLogger auditLogger,
        ILogger<TotpController> logger, IApi api = null)
    {
        _totp = totp;
        _userManager = userManager;
        _auditLogger = auditLogger;
        _logger = logger;
        _api = api;
    }

    /// <summary>
    /// Gets the current user's TOTP enrollment status.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Status()
    {
        var user = await _userManager.GetUserAsync(HttpContext.User);
        if (user == null)
        {
            return Unauthorized();
        }

        return Ok(await _totp.GetStatusAsync(user.Id));
    }

    /// <summary>
    /// Begins a new (or replacement) TOTP enrollment for the current user.
    /// Regenerating an existing, confirmed enrollment requires the
    /// account's password.
    /// </summary>
    [HttpPost("enroll")]
    [AuthRateLimit(IdentityModuleExtensions.AuthRateLimitPolicies.TotpEnroll)]
    public async Task<IActionResult> BeginEnrollment([FromBody] BeginTotpEnrollmentRequest request)
    {
        var user = await _userManager.GetUserAsync(HttpContext.User);
        if (user == null)
        {
            return Unauthorized();
        }

        var status = await _totp.GetStatusAsync(user.Id);
        if (status.Enrolled)
        {
            if (string.IsNullOrEmpty(request?.Password) || !await _userManager.CheckPasswordAsync(user, request.Password))
            {
                return BadRequest("Enter your password to set up a new authenticator.");
            }
        }

        return Ok(_totp.BeginEnrollment(user, await GetIssuerAsync()));
    }

    /// <summary>
    /// Confirms a TOTP enrollment with a code from the authenticator app.
    /// </summary>
    [HttpPost("confirm")]
    [AuthRateLimit(IdentityModuleExtensions.AuthRateLimitPolicies.TotpEnroll)]
    public async Task<IActionResult> ConfirmEnrollment([FromBody] ConfirmTotpEnrollmentRequest request)
    {
        var user = await _userManager.GetUserAsync(HttpContext.User);
        if (user == null)
        {
            return Unauthorized();
        }

        var confirmed = await _totp.ConfirmEnrollmentAsync(user, request?.Token, request?.Code);
        if (!confirmed)
        {
            return BadRequest("The code is incorrect or has expired. Please try again.");
        }

        _auditLogger.LogEvent(SecurityAuditEvent.MethodEnrolled, "totp", SecurityAuditResult.Success, user.Id);

        return Ok(await _totp.GetStatusAsync(user.Id));
    }

    /// <summary>
    /// Revokes the current user's TOTP enrollment. Requires the account's
    /// password.
    /// </summary>
    [HttpDelete]
    public async Task<IActionResult> Revoke([FromBody] RevokeTotpRequest request)
    {
        var user = await _userManager.GetUserAsync(HttpContext.User);
        if (user == null)
        {
            return Unauthorized();
        }

        if (string.IsNullOrEmpty(request?.Password) || !await _userManager.CheckPasswordAsync(user, request.Password))
        {
            return BadRequest("Enter your password to remove your authenticator.");
        }

        var revoked = await _totp.RevokeAsync(user.Id);

        if (revoked)
        {
            _auditLogger.LogEvent(SecurityAuditEvent.MethodRevoked, "totp", SecurityAuditResult.Success, user.Id);
        }

        return Ok();
    }

    /// <summary>
    /// Gets the TOTP enrollment status of the given user.
    /// </summary>
    /// <param name="userId">The user id</param>
    [HttpGet("user/{userId:guid}")]
    [Authorize(Policy = Permissions.UsersEdit)]
    public async Task<IActionResult> UserStatus(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user == null)
        {
            return NotFound();
        }

        return Ok(await _totp.GetStatusAsync(user.Id));
    }

    /// <summary>
    /// Begins a new (or replacement) TOTP enrollment for the given user.
    /// </summary>
    /// <param name="userId">The user id</param>
    /// <param name="request">The acting administrator's password</param>
    [HttpPost("user/{userId:guid}/enroll")]
    [Authorize(Policy = Permissions.UsersSave)]
    [AuthRateLimit(IdentityModuleExtensions.AuthRateLimitPolicies.TotpEnroll)]
    public async Task<IActionResult> BeginUserEnrollment(Guid userId, [FromBody] BeginTotpEnrollmentRequest request)
    {
        if (!await CheckCallerPasswordAsync(request?.Password))
        {
            return BadRequest("Enter your own password to set up an authenticator for this user.");
        }

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user == null)
        {
            return NotFound();
        }

        return Ok(_totp.BeginEnrollment(user, await GetIssuerAsync()));
    }

    /// <summary>
    /// Confirms a TOTP enrollment for the given user. The enrollment token
    /// was only handed out after the administrator's password was checked,
    /// and is bound to the user it was created for.
    /// </summary>
    /// <param name="userId">The user id</param>
    /// <param name="request">The enrollment token and code</param>
    [HttpPost("user/{userId:guid}/confirm")]
    [Authorize(Policy = Permissions.UsersSave)]
    [AuthRateLimit(IdentityModuleExtensions.AuthRateLimitPolicies.TotpEnroll)]
    public async Task<IActionResult> ConfirmUserEnrollment(Guid userId, [FromBody] ConfirmTotpEnrollmentRequest request)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user == null)
        {
            return NotFound();
        }

        var confirmed = await _totp.ConfirmEnrollmentAsync(user, request?.Token, request?.Code);
        if (!confirmed)
        {
            return BadRequest("The code is incorrect or has expired. Please try again.");
        }

        LogAdminChange(SecurityAuditEvent.MethodEnrolled, user.Id);

        return Ok(await _totp.GetStatusAsync(user.Id));
    }

    /// <summary>
    /// Revokes the given user's TOTP enrollment.
    /// </summary>
    /// <param name="userId">The user id</param>
    /// <param name="request">The acting administrator's password</param>
    [HttpDelete("user/{userId:guid}")]
    [Authorize(Policy = Permissions.UsersSave)]
    [AuthRateLimit(IdentityModuleExtensions.AuthRateLimitPolicies.TotpEnroll)]
    public async Task<IActionResult> RevokeUser(Guid userId, [FromBody] RevokeTotpRequest request)
    {
        if (!await CheckCallerPasswordAsync(request?.Password))
        {
            return BadRequest("Enter your own password to remove this user's authenticator.");
        }

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user == null)
        {
            return NotFound();
        }

        if (await _totp.RevokeAsync(user.Id))
        {
            LogAdminChange(SecurityAuditEvent.MethodRevoked, user.Id);
        }

        return Ok();
    }

    /// <summary>
    /// Checks the signed in user's password. Failed attempts count towards
    /// the account lockout, so a hijacked session can't be used to guess it.
    /// </summary>
    private async Task<bool> CheckCallerPasswordAsync(string password)
    {
        var caller = await _userManager.GetUserAsync(HttpContext.User);
        if (caller == null || string.IsNullOrEmpty(password) || await _userManager.IsLockedOutAsync(caller))
        {
            return false;
        }

        if (await _userManager.CheckPasswordAsync(caller, password))
        {
            await _userManager.ResetAccessFailedCountAsync(caller);
            return true;
        }

        await _userManager.AccessFailedAsync(caller);
        return false;
    }

    private void LogAdminChange(string eventType, Guid userId)
    {
        _auditLogger.LogEvent(eventType, "totp", SecurityAuditResult.Success, userId);
        _logger.LogInformation("TOTP {Event} for user {UserId} by administrator {AdminId}",
            eventType, userId, _userManager.GetUserId(HttpContext.User));
    }

    /// <summary>
    /// Gets the title of the site matching the request's hostname, falling
    /// back to the default site. Returns null when the site has no title of
    /// its own, which includes the "Default Site" seeded on a new install.
    /// </summary>
    private async Task<string> GetIssuerAsync()
    {
        if (_api == null)
        {
            return null;
        }

        var site = await _api.Sites.GetByHostnameAsync(HttpContext.Request.Host.Host)
            ?? await _api.Sites.GetDefaultAsync();

        return site?.Title != "Default Site" ? site?.Title : null;
    }
}
