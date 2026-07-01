using FlowLing.Core.Security;
using Xunit;

namespace FlowLing.Tests.Services;

public class ApiKeyProtectorTests
{
    [Fact]
    public void Dpapi_round_trip_uses_versioned_envelope()
    {
        var protector = new DpapiApiKeyProtector();

        var protectedValue = protector.Protect("sk-secret-value");

        Assert.StartsWith("dpapi:v1:", protectedValue, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-secret-value", protectedValue, StringComparison.Ordinal);
        Assert.True(protector.TryUnprotect(protectedValue, out var plaintext));
        Assert.Equal("sk-secret-value", plaintext);
    }

    [Fact]
    public void Malformed_ciphertext_is_rejected_without_throwing()
    {
        var protector = new DpapiApiKeyProtector();

        var success = protector.TryUnprotect("dpapi:v1:not-base64", out var plaintext);

        Assert.False(success);
        Assert.Equal("", plaintext);
    }
}
