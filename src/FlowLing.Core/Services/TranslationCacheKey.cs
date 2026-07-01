using System.Security.Cryptography;
using System.Text;

namespace FlowLing.Core.Services;

public static class TranslationCacheKey
{
    public static string Build(
        string text,
        string targetLanguage,
        string engineId,
        string modelId,
        string promptType,
        string protocolVersion)
    {
        var textHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
        return string.Join(
            "|",
            textHash,
            targetLanguage,
            engineId,
            modelId,
            promptType,
            protocolVersion);
    }
}
