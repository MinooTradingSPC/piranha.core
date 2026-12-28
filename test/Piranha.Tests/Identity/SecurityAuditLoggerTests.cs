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
