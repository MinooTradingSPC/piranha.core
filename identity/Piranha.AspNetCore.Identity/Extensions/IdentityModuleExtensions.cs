/*
 * Copyright (c) .NET Foundation and Contributors
 *
 * This software may be modified and distributed under the terms
 * of the MIT license. See the LICENSE file for details.
 *
 * https://github.com/piranhacms/piranha.core
 *
 */

using Fido2NetLib;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Piranha;
using Piranha.AspNetCore.Identity;
using Piranha.AspNetCore.Identity.Data;
using Piranha.AspNetCore.Identity.Services;
using Piranha.Manager;
using Piranha.Manager.LocalAuth;

using IDb = Piranha.AspNetCore.Identity.IDb;
using Module = Piranha.AspNetCore.Identity.Module;

public static class IdentityModuleExtensions
{
    /// <summary>
    /// Rate limiter policy names for the Manager passkey/auth endpoints.
    /// Kept internal to the module so the policies and their consumers
    /// can't drift apart.
    /// </summary>
    internal static class AuthRateLimitPolicies
    {
        public const string AuthOptions = "PiranhaAuthOptions";
        public const string AuthVerify = "PiranhaAuthVerify";
        public const string PasskeyRegister = "PiranhaPasskeyRegister";
        public const string TotpEnroll = "PiranhaTotpEnroll";
        public const string EmailOtpRequest = "PiranhaEmailOtpRequest";
    }

    /// <summary>
    /// Adds the Piranha identity module.
    /// </summary>
    /// <param name="services">The current service collection</param>
    /// <param name="dbOptions">Options for configuring the database</param>
    /// <param name="identityOptions">Optional options for identity</param>
    /// <param name="cookieOptions">Optional options for cookies</param>
    /// <param name="passkeyOptions">Optional options for WebAuthn/passkey sign-in. The
    /// default configuration only works for local development - hosts serving the
    /// Manager over a real domain must set <see cref="Fido2Configuration.RPID"/>
    /// and <see cref="Fido2Configuration.Origins"/>.</param>
    /// <returns>The services</returns>
    public static IServiceCollection AddPiranhaIdentity<T>(this IServiceCollection services,
        Action<DbContextOptionsBuilder> dbOptions,
        Action<IdentityOptions> identityOptions = null,
        Action<CookieAuthenticationOptions> cookieOptions = null,
        Action<Fido2Configuration> passkeyOptions = null)
        where T : Db<T>
    {
        services
            .AddRazorPages()
            .AddRazorPagesOptions(options =>
        {
            options.Conventions.AllowAnonymousToAreaPage("Manager", "/login");
        });

        // Add the identity module
        App.Modules.Register<Module>();

        // Setup authorization policies
        services.AddAuthorization(o =>
        {
            // Role policies
            o.AddPolicy(Permissions.Roles, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Roles, Permissions.Roles);
            });
            o.AddPolicy(Permissions.RolesAdd, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Roles, Permissions.Roles);
                policy.RequireClaim(Permissions.RolesAdd, Permissions.RolesAdd);
            });
            o.AddPolicy(Permissions.RolesDelete, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Roles, Permissions.Roles);
                policy.RequireClaim(Permissions.RolesDelete, Permissions.RolesDelete);
            });
            o.AddPolicy(Permissions.RolesEdit, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Roles, Permissions.Roles);
                policy.RequireClaim(Permissions.RolesEdit, Permissions.RolesEdit);
            });
            o.AddPolicy(Permissions.RolesSave, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Roles, Permissions.Roles);
                policy.RequireClaim(Permissions.RolesSave, Permissions.RolesSave);
            });

            // User policies
            o.AddPolicy(Permissions.Users, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Users, Permissions.Users);
            });
            o.AddPolicy(Permissions.UsersAdd, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Users, Permissions.Users);
                policy.RequireClaim(Permissions.UsersAdd, Permissions.UsersAdd);
            });
            o.AddPolicy(Permissions.UsersDelete, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Users, Permissions.Users);
                policy.RequireClaim(Permissions.UsersDelete, Permissions.UsersDelete);
            });
            o.AddPolicy(Permissions.UsersEdit, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Users, Permissions.Users);
                policy.RequireClaim(Permissions.UsersEdit, Permissions.UsersEdit);
            });
            o.AddPolicy(Permissions.UsersSave, policy =>
            {
                policy.RequireClaim(Permission.Admin, Permission.Admin);
                policy.RequireClaim(Permissions.Users, Permissions.Users);
                policy.RequireClaim(Permissions.UsersSave, Permissions.UsersSave);
            });
        });

        services.AddDbContext<T>(dbOptions);
        services.AddScoped<IDb, T>();
        services.AddScoped<T, T>();
        services.AddIdentity<User, Role>()
            .AddEntityFrameworkStores<T>()
            .AddDefaultTokenProviders();
        services.Configure(identityOptions != null ? identityOptions : SetDefaultOptions);
        services.ConfigureApplicationCookie(cookieOptions != null ? cookieOptions : SetDefaultCookieOptions);
        services.AddScoped<ISecurity, IdentitySecurity>();

        // Passkey/WebAuthn support
        var fido2Config = new Fido2Configuration();
        (passkeyOptions ?? SetDefaultPasskeyOptions).Invoke(fido2Config);
        services.AddSingleton(fido2Config);
        services.AddSingleton<IFido2>(sp => new Fido2NetLib.Fido2(sp.GetRequiredService<Fido2Configuration>(), null));
        services.AddScoped<IPasskeyService, PasskeyService>();
        services.AddScoped<IPasskeyLoginSupport, PasskeyLoginSupport>();

        // TOTP authenticator-app support
        services.AddScoped<ITotpService, TotpService>();
        services.AddScoped<ITwoFactorSignIn, TwoFactorSignIn>();

        // Email-otp recovery/bootstrap sign-in. IEmailSender is optional -
        // see AddPiranhaSmtpEmailSender() and IEmailSender's own doc comment.
        services.AddScoped<IRecoveryService, RecoveryService>();

        // Per-IP rate limiting for the anonymous auth-discovery/verification
        // and authenticated passkey-registration/TOTP-enrollment endpoints.
        // Applied via AuthRateLimitAttribute as an MVC filter (see its own
        // doc comment for why, instead of the ASP.NET Core rate-limiting
        // middleware).
        services.AddSingleton<AuthRateLimiters>();

        // Structured audit logging for the events above, plus lockouts and
        // rate-limit hits (see ISecurityAuditLogger).
        services.AddHttpContextAccessor();
        services.AddScoped<ISecurityAuditLogger, SecurityAuditLogger>();

        return services;
    }

    /// <summary>
    /// Sets the default passkey/WebAuthn options if none was provided. These
    /// defaults only work for local development on localhost, including the
    /// default Kestrel URLs (http://localhost:5000 and https://localhost:5001).
    /// WebAuthn compares the full origin, so scheme and port must match. Any
    /// other host must configure <see cref="Fido2Configuration.RPID"/>
    /// and <see cref="Fido2Configuration.Origins"/> to match the real domain
    /// the Manager is served from.
    /// </summary>
    private static void SetDefaultPasskeyOptions(Fido2Configuration options)
    {
        options.RPID = "localhost";
        options.RPName = "Piranha Manager";
        options.Origins = new HashSet<string>
        {
            "https://localhost",
            "http://localhost:5000",
            "https://localhost:5001"
        };
    }

    /// <summary>
    /// Registers the default, SMTP-backed <see cref="IEmailSender"/>, used
    /// to deliver email-otp recovery codes. Optional - without it, recovery
    /// codes are generated and logged but never actually sent, though the
    /// sign-in flow's responses stay generic either way. Call this after
    /// <see cref="AddPiranhaIdentity{T}"/>.
    /// </summary>
    /// <param name="services">The current service collection</param>
    /// <param name="options">The SMTP options</param>
    /// <returns>The services</returns>
    public static IServiceCollection AddPiranhaSmtpEmailSender(this IServiceCollection services,
        Action<SmtpOptions> options)
    {
        var smtpOptions = new SmtpOptions();
        options.Invoke(smtpOptions);

        services.AddSingleton(smtpOptions);
        services.AddScoped<IEmailSender, SmtpEmailSender>();

        return services;
    }

    /// <summary>
    /// Adds the Piranha identity module.
    /// </summary>
    /// <param name="services">The current service collection</param>
    /// <param name="dbOptions">Options for configuring the database</param>
    /// <param name="identityOptions">Optional options for identity</param>
    /// <param name="cookieOptions">Optional options for cookies</param>
    /// <returns>The services</returns>
    /// <param name="passkeyOptions">Optional options for WebAuthn/passkey sign-in</param>
    public static IServiceCollection AddPiranhaIdentityWithSeed<T, TSeed>(this IServiceCollection services,
        Action<DbContextOptionsBuilder> dbOptions,
        Action<IdentityOptions> identityOptions = null,
        Action<CookieAuthenticationOptions> cookieOptions = null,
        Action<Fido2Configuration> passkeyOptions = null)
        where T : Db<T>
        where TSeed : class, IIdentitySeed
    {
        services = AddPiranhaIdentity<T>(services, dbOptions, identityOptions, cookieOptions, passkeyOptions);
        services.AddScoped<IIdentitySeed, TSeed>();

        return services;
    }

    /// <summary>
    /// Adds the Piranha identity module.
    /// </summary>
    /// <param name="services">The current service collection</param>
    /// <param name="dbOptions">Options for configuring the database</param>
    /// <param name="identityOptions">Optional options for identity</param>
    /// <param name="cookieOptions">Optional options for cookies</param>
    /// <param name="passkeyOptions">Optional options for WebAuthn/passkey sign-in</param>
    /// <returns>The services</returns>
    public static IServiceCollection AddPiranhaIdentityWithSeed<T>(this IServiceCollection services,
        Action<DbContextOptionsBuilder> dbOptions,
        Action<IdentityOptions> identityOptions = null,
        Action<CookieAuthenticationOptions> cookieOptions = null,
        Action<Fido2Configuration> passkeyOptions = null)
        where T : Db<T>
    {
        return AddPiranhaIdentityWithSeed<T, DefaultIdentitySeed>(services, dbOptions, identityOptions, cookieOptions, passkeyOptions);
    }

    /// <summary>
    /// Sets the default identity options if none was provided. Please note that
    /// these settings provide very LOW security in terms of password rules, but
    /// this is just so the default user can be seeded on first startup.
    /// </summary>
    /// <param name="options">The identity options</param>
    private static void SetDefaultOptions(IdentityOptions options)
    {
        // Password settings
        options.Password.RequireDigit = false;
        options.Password.RequiredLength = 6;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireLowercase = false;
        options.Password.RequiredUniqueChars = 1;

        // Lockout settings
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(30);
        options.Lockout.MaxFailedAccessAttempts = 10;
        options.Lockout.AllowedForNewUsers = true;

        // User settings
        options.User.RequireUniqueEmail = true;
    }

    /// <summary>
    /// Sets the default cookie options if none was provided.
    /// </summary>
    /// <param name="options">The cookie options</param>
    private static void SetDefaultCookieOptions(CookieAuthenticationOptions options)
    {
        options.Cookie.HttpOnly = true;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        options.LoginPath = "/manager/login";
        options.AccessDeniedPath = "/manager/login";
        options.SlidingExpiration = true;
    }

    /// <summary>
    /// Uses the Piranha identity module.
    /// </summary>
    /// <param name="builder">The current application builder</param>
    /// <returns>The builder</returns>
    public static IApplicationBuilder UsePiranhaIdentity(this IApplicationBuilder builder)
    {
        // Set logout url to point to local auth
        Piranha.App.Modules.Manager().LogoutUrl = "~/manager/logout";

        //
        // Add the embedded resources
        //
        return builder.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new EmbeddedFileProvider(typeof(IdentityModuleExtensions).Assembly, "Piranha.AspNetCore.Identity.assets"),
            RequestPath = "/manager/identity"
        });
    }
}