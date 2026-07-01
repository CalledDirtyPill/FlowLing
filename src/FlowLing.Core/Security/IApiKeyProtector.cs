namespace FlowLing.Core.Security;

public interface IApiKeyProtector
{
    bool IsProtected(string value);
    string Protect(string plaintext);
    bool TryUnprotect(string protectedValue, out string plaintext);
}
