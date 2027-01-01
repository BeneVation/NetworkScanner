using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using NetworkScanner.Core;

namespace NetworkScanner.Agent;

public sealed record StoredToken(string Name, string Hash, bool ReadOnly);

public sealed record PairingCode(string Hash, DateTimeOffset Expires, int Failures);

/// <summary>Pairing codes and access tokens. Only hashes are stored.</summary>
public sealed class Access(IStore store)
{
    private const int MaxFailures = 5;
    private const string CodeKey = "pairing-code";
    private const string TokensKey = "tokens";

    // Without 0, O, 1, I and L, which are easy to mix up.
    private const string Letters = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    private readonly Lock _lock = new();

    public string CreateCode()
    {
        var code = RandomNumberGenerator.GetString(Letters, 8);
        store.SetSetting(CodeKey, JsonSerializer.Serialize(new PairingCode(Hash(code), DateTimeOffset.UtcNow.AddMinutes(10), 0)));
        return $"{code[..4]} {code[4..]}";
    }

    /// <summary>Exchanges a code for a token. A code works once and dies after a few wrong attempts.</summary>
    public string? Pair(string code, string name)
    {
        lock (_lock)
        {
            if (store.GetSetting(CodeKey) is not { } json || JsonSerializer.Deserialize<PairingCode>(json) is not { } stored
                || stored.Expires < DateTimeOffset.UtcNow)
            {
                return null;
            }

            if (!FixedEquals(stored.Hash, Hash(code.Trim().ToUpperInvariant())))
            {
                stored = stored with { Failures = stored.Failures + 1 };
                store.SetSetting(CodeKey, stored.Failures >= MaxFailures ? null : JsonSerializer.Serialize(stored));
                return null;
            }

            store.SetSetting(CodeKey, null);
            return CreateToken(name, false);
        }
    }

    public string CreateToken(string name, bool readOnly)
    {
        lock (_lock)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            SaveTokens([.. Tokens(), new StoredToken(Registry.Clean(name) ?? "Unnamed", Hash(token), readOnly)]);
            return token;
        }
    }

    public StoredToken? Find(string? header)
    {
        const string scheme = "Bearer ";
        if (header is null || !header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var hash = Hash(header[scheme.Length..].Trim());
        return Tokens().FirstOrDefault(t => FixedEquals(t.Hash, hash));
    }

    public void Revoke(StoredToken token)
    {
        lock (_lock)
        {
            SaveTokens([.. Tokens().Where(t => t.Hash != token.Hash)]);
        }
    }

    public IReadOnlyList<StoredToken> Tokens() =>
        store.GetSetting(TokensKey) is { } json ? JsonSerializer.Deserialize<List<StoredToken>>(json)! : [];

    private void SaveTokens(List<StoredToken> tokens) => store.SetSetting(TokensKey, JsonSerializer.Serialize(tokens));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}

public static class AgentFolder
{
    /// <summary>
    /// Makes a folder that only the system, administrators and the current account can open.
    /// An existing folder keeps its rights, because the installer has already set them.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void Create(string folder)
    {
        if (Directory.Exists(folder))
        {
            return;
        }

        var rights = new DirectorySecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var user = WindowsIdentity.GetCurrent();
        foreach (var account in new[]
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            user.User!,
        })
        {
            rights.AddAccessRule(new FileSystemAccessRule(
                account, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        }

        rights.CreateDirectory(folder);
    }
}

public static class AgentCertificate
{
    /// <summary>Loads the agent's own certificate, or makes one on the first start.</summary>
    public static X509Certificate2 Load(IStore store, IPlatform platform)
    {
        const string key = "certificate";
        if (store.GetSetting(key) is { } saved)
        {
            return X509CertificateLoader.LoadPkcs12(platform.Unprotect(Convert.FromBase64String(saved)), null);
        }

        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=NetworkScanner Agent", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        var bytes = certificate.Export(X509ContentType.Pkcs12);
        store.SetSetting(key, Convert.ToBase64String(platform.Protect(bytes)));

        // Loaded again, because Windows cannot use the freshly made key for TLS.
        return X509CertificateLoader.LoadPkcs12(bytes, null);
    }
}
