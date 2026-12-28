/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

namespace Piranha.Manager.LocalAuth;

/// <summary>
/// Interface for services implementing local authorization.
/// </summary>
public interface ISecurity
{
    /// <summary>
    /// Authenticates and signs in the user with the
    /// given credentials.
    /// </summary>
    /// <param name="context">The current application context</param>
    /// <param name="username">The username</param>
    /// <param name="password">The password</param>
    /// <returns>If the user was signed in</returns>
    Task<LoginResult> SignIn(object context, string username, string password);

    /// <summary>
    /// Completes a sign in that returned <see cref="LoginResult.RequiresTwoFactor"/>.
    /// </summary>
    /// <param name="context">The current application context</param>
    /// <param name="code">The authenticator code</param>
    /// <returns>If the user was signed in</returns>
    Task<LoginResult> SignInTwoFactor(object context, string code) => Task.FromResult(LoginResult.Failed);

    /// <summary>
    /// Gets if a sign in is waiting for its authenticator code.
    /// </summary>
    /// <param name="context">The current application context</param>
    Task<bool> IsTwoFactorPending(object context) => Task.FromResult(false);

    /// <summary>
    /// Signs out the current user.
    /// </summary>
    /// <param name="context">The current application context</param>
    Task SignOut(object context);
}
