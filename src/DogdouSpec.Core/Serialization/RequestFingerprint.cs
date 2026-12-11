using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace DogdouSpec.Core.Serialization;

internal static class RequestFingerprint
{
    internal static string Canonical(XElement request) => Hash(ManagedDocumentSerializer.SerializeToBytes(request));

    internal static string Legacy(XElement request) => Hash(Encoding.UTF8.GetBytes(request.ToString(SaveOptions.DisableFormatting)));

    // The old LINQ-to-XML serialization used the host newline. Accept either
    // representation only when the caller also checks the exact persisted prose.
    internal static bool MatchesLegacy(XElement request, string? stored)
    {
        if (stored == null) return false;
        var lf = request.ToString(SaveOptions.DisableFormatting).Replace("\r\n", "\n", StringComparison.Ordinal);
        return stored == Hash(Encoding.UTF8.GetBytes(lf)) ||
            stored == Hash(Encoding.UTF8.GetBytes(lf.Replace("\n", "\r\n", StringComparison.Ordinal)));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
