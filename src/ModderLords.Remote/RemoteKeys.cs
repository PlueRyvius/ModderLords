using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace ModderLords.Remote;

/// <summary>
/// ModderLords' own SSH key for a remote host: RSA 3072, made with .NET's own cryptography, one per host. The private
/// key is stored encrypted for the current Windows user (DPAPI), so a copied file is useless on another account or
/// PC. The public half goes into the host's authorized_keys once, over the one connection made with the password.
/// </summary>
public static class RemoteKeys
{
    public const string Comment = "modderlords";

    private static string PathFor(string hostName) => Path.Combine(RemoteHosts.Dir, RemoteHosts.Slug(hostName) + ".key");

    public static bool Exists(string hostName) => File.Exists(PathFor(hostName));

    /// <summary>The host's private key as PEM, made and stored on first use.</summary>
    public static string PrivatePem(string hostName)
    {
        var path = PathFor(hostName);
        if (File.Exists(path))
            return Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(path)));
        using var rsa = RSA.Create(3072);
        var pem = rsa.ExportRSAPrivateKeyPem();
        Directory.CreateDirectory(RemoteHosts.Dir);
        File.WriteAllBytes(path, Protect(Encoding.UTF8.GetBytes(pem)));
        return pem;
    }

    /// <summary>The authorized_keys line for the host's key.</summary>
    public static string PublicLine(string hostName)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(PrivatePem(hostName));
        return OpenSshPublicLine(rsa.ExportParameters(false));
    }

    /// <summary>"ssh-rsa BASE64 comment": the key type, exponent and modulus as SSH strings and mpints (RFC 4253).</summary>
    public static string OpenSshPublicLine(RSAParameters key)
    {
        using var blob = new MemoryStream();
        WriteString(blob, Encoding.ASCII.GetBytes("ssh-rsa"));
        WriteString(blob, Mpint(key.Exponent!));
        WriteString(blob, Mpint(key.Modulus!));
        return "ssh-rsa " + Convert.ToBase64String(blob.ToArray()) + " " + Comment;
    }

    private static byte[] Mpint(byte[] bigEndianUnsigned)
    {
        var value = new BigInteger(bigEndianUnsigned, isUnsigned: true, isBigEndian: true);
        return value.ToByteArray(isUnsigned: false, isBigEndian: true); // a leading 0 when the top bit is set
    }

    private static void WriteString(Stream s, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        s.Write(length);
        s.Write(data);
    }

    private static byte[] Protect(byte[] data) => OperatingSystem.IsWindows()
        ? ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)
        : data;

    private static byte[] Unprotect(byte[] data) => OperatingSystem.IsWindows()
        ? ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser)
        : data;
}
