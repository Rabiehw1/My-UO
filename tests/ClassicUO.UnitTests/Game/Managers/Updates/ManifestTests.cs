using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClassicUO.Game.Managers.Updates;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers.Updates;

public sealed class ManifestTests
{
    [Fact]
    public async Task RequiresSignedPlatformVersionLengthAndDigestBeforeSwap()
    {
        using RSA key = RSA.Create(3072);
        string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        Version version = new(99999, 1, 1);
        const string name = "LordBritishKW-win-x64.zip";
        using var package = new MemoryStream();
        using (var archive = new ZipArchive(package, ZipArchiveMode.Create, true))
        {
            foreach (string file in new[] { "v.txt", "settings.json", "app.dll" })
            {
                using var writer = new StreamWriter(archive.CreateEntry(file).Open());
                writer.Write(file == "v.txt" ? version.ToString() : "updated");
            }
        }

        byte[] bytes = package.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        byte[] manifest = Encoding.UTF8.GetBytes($"my-uo-v1\n{version}\nwin-x64\n{name}\n{bytes.Length}\n{hash}\n");
        byte[] signature = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        string Verify(string platform, Version expected) =>
            UpdateManifest.Verify(manifest, signature, publicKey, expected, platform, name, bytes.Length);
        Assert.Throws<InvalidDataException>(() => Verify("linux-x64", version));
        Assert.Throws<InvalidDataException>(() => Verify("win-x64", new Version(1, 2, 3)));
        signature[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => Verify("win-x64", version));
        signature[0] ^= 1;
        var update = new AvailableUpdate(version, "", "https://example.invalid/", bytes.Length, Verify("win-x64", version));

        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string marker = Path.Combine(root, "v.txt");
            string settings = Path.Combine(root, "settings.json");
            File.WriteAllText(marker, "30.0.0");
            File.WriteAllText(settings, "mine");
            async Task Install(byte[] data)
            {
                using var client = new HttpClient(new Response(data));
                await UpdateInstaller.InstallAsync(update, root, client, new Progress<float>(), CancellationToken.None);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() => Install(bytes[..^1]));
            await Assert.ThrowsAsync<InvalidDataException>(() => Install([.. bytes, 0]));
            bytes[0] ^= 1;
            await Assert.ThrowsAsync<InvalidDataException>(() => Install(bytes));
            Assert.Equal("30.0.0", File.ReadAllText(marker));
            Assert.Empty(Directory.GetDirectories(root));
            bytes[0] ^= 1;
            await Install(bytes);
            Assert.Equal(version.ToString(), File.ReadAllText(marker));
            Assert.Equal("mine", File.ReadAllText(settings));
            Assert.Equal("updated", File.ReadAllText(Path.Combine(root, "app.dll")));
            Assert.False(UpdateInstaller.RecoverOnStartup(root));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class Response(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
