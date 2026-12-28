/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using Piranha.AspNetCore.Identity.Data;
using Piranha.Manager.LocalAuth;

namespace Piranha.AspNetCore.Identity.Services;

/// <summary>
/// The second sign-in step for users with a confirmed authenticator app.
/// Passing the first step only stores a short lived, protected cookie naming
/// the user. No session exists until the authenticator code is accepted.
/// </summary>
public interface ITwoFactorSignIn
{
    /// <summary>
    /// Gets if the user has to enter an authenticator code to sign in.
    /// </summary>
    /// <param name="user">The user</param>
    Task<bool> IsRequiredAsync(User user);

    /// <summary>
    /// Checks the password of a user that requires a code, and starts the
    /// second step if it's correct.
    /// </summary>
    /// <param name="user">The user</param>
    /// <param name="password">The password</param>
    /// <returns><see cref="LoginResult.RequiresTwoFactor"/> when the password is correct</returns>
    Task<LoginResult> CheckPasswordAsync(User user, string password);

    /// <summary>
    /// Starts the second step for a user that has passed the first one.
    /// </summary>
    /// <param name="user">The user</param>
    Task BeginAsync(User user);

    /// <summary>
    /// Gets if the current request has a second step waiting.
    /// </summary>
    Task<bool> IsPendingAsync();

    /// <summary>
    /// Verifies the code for the pending user and signs them in.
    /// </summary>
    /// <param name="code">The 6-digit code</param>
    Task<LoginResult> CompleteAsync(string code);
}
