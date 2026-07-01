using System.Security.Cryptography;
using System.Text;

namespace FlowLing.Core.Security;

public sealed class DpapiApiKeyProtector : IApiKeyProtector
{
    private const string Prefix = "dpapi:v1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FlowLing.ApiKey.v1");

    public bool IsProtected(string value) =>
        value.StartsWith("dpapi:", StringComparison.Ordinal);

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintext);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var protectedBytes = ProtectedData.Protect(
                plaintextBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public bool TryUnprotect(string protectedValue, out string plaintext)
    {
        plaintext = "";
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        try
        {
            var plaintextBytes = ProtectedData.Unprotect(
                protectedBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            try
            {
                plaintext = Encoding.UTF8.GetString(plaintextBytes);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintextBytes);
            }
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }
}
