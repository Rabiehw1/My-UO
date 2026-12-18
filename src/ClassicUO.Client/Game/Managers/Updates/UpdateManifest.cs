#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace ClassicUO.Game.Managers.Updates;

/// <summary>Signed UTF-8, LF-delimited release metadata. See release.yml for the producer.</summary>
internal static class UpdateManifest
{
    internal static string TrustedKey => typeof(UpdateManifest).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(a => a.Key == "UpdateKey")?.Value ?? string.Empty;

    internal static string Verify(byte[] manifest, byte[] signature, string trustedKey, Version version,
        string platform, string asset, long size)
    {
        using RSA rsa = RSA.Create();
        byte[] key = Convert.FromBase64String(trustedKey);
        rsa.ImportSubjectPublicKeyInfo(key, out int consumed);
        if (consumed != key.Length || rsa.KeySize < 3072 ||
            !rsa.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Invalid release signature.");

        string[] fields = Encoding.UTF8.GetString(manifest).Split('\n');
        if (fields.Length != 7 || fields[0] != "my-uo-v1" || fields[1] != version.ToString(3) ||
            fields[2] != platform || fields[3] != asset || size <= 0 || size > 1024L * 1024 * 1024 ||
            fields[4] != size.ToString(CultureInfo.InvariantCulture) || fields[5].Length != 64 ||
            !fields[5].All(Uri.IsHexDigit) || fields[6].Length != 0)
            throw new InvalidDataException("Release metadata differs from the signed manifest.");

        return fields[5];
    }
}
