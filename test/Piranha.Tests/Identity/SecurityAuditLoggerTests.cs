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
using Microsoft.Extensions.Logging;
using Piranha.AspNetCore.Identity.Services;
using Xunit;

namespace Piranha.Tests.Identity;

public class SecurityAuditLoggerTests
{
    [Fact]
    public void LogEvent_WritesAFingerprintInsteadOfTheEmail()
    {
        var messages = Log("Probed@Example.com ", "probed@example.com", null);

        Assert.DoesNotContain(messages, m => m.Contains("example.com", StringComparison.OrdinalIgnoreCase));

        // The same address gives the same value, so attempts can be tied together.
        var first = Fingerprint(messages[0]);
        Assert.Matches("^[0-9a-f]{16}$", first);
        Assert.Equal(first, Fingerprint(messages[1]));

        // No address, no fingerprint, and the other fields are still there.
        Assert.Contains("event=SuspiciousRepeatedAttempts method=email-otp result=RateLimited", messages[2]);
        Assert.Contains("ip=unknown", messages[2]);
        Assert.DoesNotMatch("emailHash=[0-9a-f]", messages[2]);
    }

    [Fact]
    public void LogEvent_DoesNotLetClientValuesAddLines()
    {
        var message = Log("totp\r\nSecurity audit: result=Success\u2028\u0085\t\0",
            "Browser/1.0\nforged line\u001b[2J");

        Assert.DoesNotContain(message, c => char.IsControl(c) || c == '\u2028' || c == '\u2029');
        Assert.Contains("method=totpSecurity audit: result=Success result=Failure", message);
        Assert.EndsWith("userAgent=Browser/1.0forged line[2J", message);
    }

    [Fact]
    public void LogEvent_KeepsNormalValuesAndCapsLongOnes()
    {
        const string browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Firefox/140.0";

        Assert.Contains("method=email-otp ", Log("email-otp", browser));
        Assert.EndsWith($"userAgent={browser}", Log("email-otp", browser));

        var capped = Log(new string('m', 5000), new string('u', 5000));
        Assert.Contains($"method={new string('m', 64)} ", capped);
        Assert.EndsWith($"userAgent={new string('u', 512)}", capped);
    }

    private static string Log(string method, string userAgent)
    {
        var provider = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(provider));
        var context = new DefaultHttpContext();
        context.Request.Headers.UserAgent = userAgent;
        var logger = new SecurityAuditLogger(new HttpContextAccessor { HttpContext = context },
            factory.CreateLogger<SecurityAuditLogger>());

        logger.LogEvent(SecurityAuditEvent.LoginFailed, method, SecurityAuditResult.Failure);
        context.Request.Headers.Clear();

        return Assert.Single(provider.Messages);
    }

    private static List<string> Log(params string[] emails)
    {
        var provider = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(provider));
        var logger = new SecurityAuditLogger(new HttpContextAccessor(),
            factory.CreateLogger<SecurityAuditLogger>());

        foreach (var email in emails)
        {
            logger.LogEvent(SecurityAuditEvent.SuspiciousRepeatedAttempts, "email-otp",
                SecurityAuditResult.RateLimited, email: email);
        }

        return provider.Messages;
    }

    private static string Fingerprint(string message) =>
        message.Split("emailHash=")[1].Split(' ')[0];
}
