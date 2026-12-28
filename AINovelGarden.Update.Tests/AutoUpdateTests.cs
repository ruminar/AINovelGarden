using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AINovelGarden.Launcher;
using AINovelGarden.Update;
using Xunit;

namespace AINovelGarden.Update.Tests;

public sealed class AutoUpdateTests : IDisposable
{
    private readonly string _rootTempDir = Path.Combine(Path.GetTempPath(), $"AINovelGardenUpdateTests_{Guid.NewGuid():N}");

    public AutoUpdateTests()
    {
        Directory.CreateDirectory(_rootTempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootTempDir))
            {
                Directory.Delete(_rootTempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup failures
        }
    }

    [Fact]
    public void ReadManifest_VerifiesRsaPssSignature_RejectsCrossProductAndTampering()
    {
        using var oldKey = RSA.Create(2048);
        using var newKey = RSA.Create(2048);
        using var rogueKey = RSA.Create(2048);

        var oldPub = Convert.ToBase64String(oldKey.ExportSubjectPublicKeyInfo());
        var newPub = Convert.ToBase64String(newKey.ExportSubjectPublicKeyInfo());
        var profile = new UpdateProfile(
            "ruminar/AINovelGarden",
            "AINovelGarden",
            Test: false,
            new Dictionary<string, string>
            {
                ["old-key"] = oldPub,
                ["new-key"] = newPub
            });

        var manifest = new UpdateManifest(
            "AINovelGarden",
            "ruminar/AINovelGarden",
            "1.1.0",
            "win-x64",
            "AINovelGarden-1.1.0-win-x64.zip",
            1024,
            new string('a', 64));

        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, UpdatePackage.Json);
        var sigBytes = JsonSerializer.SerializeToUtf8Bytes(
            new[]
            {
                new UpdateSignature("unknown-key", Convert.ToBase64String(rogueKey.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))),
                new UpdateSignature("new-key", Convert.ToBase64String(newKey.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)))
            },
            UpdatePackage.Json);

        var verified = UpdatePackage.ReadManifest(manifestBytes, sigBytes, profile, "1.1.0");
        Assert.Equal("1.1.0", verified.Version);

        // Reject AIBlogGarden manifest even if signed with a valid key
        var foreignManifest = manifest with { Product = "AIBlogGarden", Repository = "ruminar/AIBlogGarden" };
        byte[] foreignBytes = JsonSerializer.SerializeToUtf8Bytes(foreignManifest, UpdatePackage.Json);
        var foreignSig = JsonSerializer.SerializeToUtf8Bytes(
            new[] { new UpdateSignature("new-key", Convert.ToBase64String(newKey.SignData(foreignBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))) },
            UpdatePackage.Json);
        Assert.Throws<InvalidDataException>(() => UpdatePackage.ReadManifest(foreignBytes, foreignSig, profile, "1.1.0"));

        var tampered = manifestBytes.ToArray();
        tampered[0] ^= 0x20;
        Assert.Throws<InvalidDataException>(() => UpdatePackage.ReadManifest(tampered, sigBytes, profile, "1.1.0"));
    }

    [Theory]
    [InlineData("../escape.txt", 0)]
    [InlineData("app/versions/1.1.0/CON.txt", 0)]
    [InlineData("app/versions/1.1.0/file:stream", 0)]
    [InlineData("app/versions/1.1.0/link", 0xa000 << 16)]
    [InlineData("app/versions/1.1.0/data/config/settings.json", 0)]
    [InlineData("app/versions/1.1.0/secrets.dat", 0)]
    [InlineData("app/versions/1.1.0/novels/sample/body.txt", 0)]
    [InlineData("app/versions/1.1.0/exports/novel.txt", 0)]
    [InlineData("data/novels/test/novel.json", 0)]
    public void Extract_RejectsUnsafeAndUserDataZipEntries(string unsafeEntryPath, int externalAttrs)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(unsafeEntryPath);
            entry.ExternalAttributes = externalAttrs;
        }

        buffer.Position = 0;
        var dest = Path.Combine(_rootTempDir, "extract-unsafe");
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(buffer, dest, "1.1.0"));
    }

    [Fact]
    public async Task GitHubUpdates_ChecksVersionFilters_StagesSignedPackage_AndRejectsTamperedOrForeignRedirect()
    {
        using var rsa = RSA.Create(2048);
        var pub = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        var profile = new UpdateProfile(
            "ruminar/AINovelGarden-UpdateTest",
            "AINovelGarden-UpdateTest",
            Test: true,
            new Dictionary<string, string> { ["test-key"] = pub });

        const string version = "0.2.0";
        byte[] zipBytes = CreateValidUpdateZipBytes(version);
        var manifest = new UpdateManifest(
            "AINovelGarden",
            profile.Repository,
            version,
            "win-x64",
            profile.AssetName(version),
            zipBytes.Length,
            Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant());
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, UpdatePackage.Json);
        byte[] sigBytes = JsonSerializer.SerializeToUtf8Bytes(
            new[] { new UpdateSignature("test-key", Convert.ToBase64String(rsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))) },
            UpdatePackage.Json);

        var assets = new Dictionary<string, byte[]>
        {
            [profile.AssetName(version)] = zipBytes,
            [UpdatePackage.ManifestName] = manifestBytes,
            [UpdatePackage.SignatureName] = sigBytes
        };

        Assert.Equal("0.1.11", UpdatePackage.CurrentVersion(typeof(UpdatePackage).Assembly));
        Assert.Equal("0.1.11", UpdatePackage.CurrentVersion(typeof(InstallationUpdater).Assembly));

        using (var same = new GitHubUpdates(profile, new MockGitHubHandler(profile, assets, version)))
        {
            Assert.Null(await same.CheckAsync(Version.Parse("0.2.0"), CancellationToken.None));
            Assert.Null(await same.CheckAsync(Version.Parse("1.0.0"), CancellationToken.None));
        }

        var layout = PrepareLayout("stage-ok", "0.1.0");
        using (var valid = new GitHubUpdates(profile, new MockGitHubHandler(profile, assets, "v" + version)))
        {
            var candidate = await valid.CheckAsync(Version.Parse("0.1.0"), CancellationToken.None);
            Assert.NotNull(candidate);
            Assert.Equal("0.2.0", candidate!.Version);

            await valid.StageAsync(candidate, layout, CancellationToken.None);
            var pending = UpdateLayout.Read<PendingUpdate>(layout.PendingPath);
            Assert.NotNull(pending);
            Assert.Equal("0.2.0", pending!.Version);
        }

        var corruptLayout = PrepareLayout("stage-corrupt", "0.1.0");
        using (var corrupt = new GitHubUpdates(profile, new MockGitHubHandler(profile, assets, version, corruptZip: true)))
        {
            var candidate = (await corrupt.CheckAsync(Version.Parse("0.1.0"), CancellationToken.None))!;
            await Assert.ThrowsAsync<InvalidDataException>(() => corrupt.StageAsync(candidate, corruptLayout, CancellationToken.None));
            Assert.False(File.Exists(corruptLayout.PendingPath));
        }

        using (var redirect = new GitHubUpdates(profile, new MockGitHubHandler(profile, assets, version, foreignRedirect: true)))
        {
            var candidate = (await redirect.CheckAsync(Version.Parse("0.1.0"), CancellationToken.None))!;
            await Assert.ThrowsAsync<InvalidDataException>(() => redirect.StageAsync(candidate, corruptLayout, CancellationToken.None));
        }
    }

    [Fact]
    public void InstallationUpdater_RecoversFromLockedFailure_AndPreservesNovelUserData()
    {
        var layout = PrepareLayout("recovery", "0.1.0");

        var userFiles = new[]
        {
            WriteFile(Path.Combine(layout.Data, "config", "settings.json"), """{"checkUpdatesOnStartup":true}"""),
            WriteFile(Path.Combine(layout.Data, "config", "secrets.dat"), "encrypted-dpapi-blob"),
            WriteFile(Path.Combine(layout.Data, "novels", "20261216_test", "story-bible.md"), "# 設定資料"),
            WriteFile(Path.Combine(layout.Data, "novels", "20261216_test", "episodes", "ep001", "body.txt"), "小説本文"),
            WriteFile(Path.Combine(layout.Data, "novels", "20261216_test", "episodes", "ep001", "images", "ill-01_v1.png"), "png-bytes"),
            WriteFile(Path.Combine(layout.Data, "assets", "images", "ref_char.png"), "char-sheet")
        };
        var expectedHashes = userFiles.Select(UpdatePackage.HashFile).ToArray();

        string workDir = layout.NewWorkDirectory();
        string workName = Path.GetFileName(workDir);
        string candidateDir = Directory.CreateDirectory(layout.VersionDirectory("0.2.0")).FullName;
        string candidateExe = layout.ApplicationPath("0.2.0");
        File.WriteAllText(candidateExe, "failed-new-binary");
        File.WriteAllText(Path.Combine(candidateDir, ".update-owner"), workName);

        string originalLauncherHash = UpdatePackage.HashFile(layout.Launcher);
        File.Copy(layout.Launcher, Path.Combine(workDir, "launcher-backup.exe"));
        File.WriteAllText(layout.Launcher, "corrupted-new-launcher");

        layout.WritePending(new PendingUpdate("0.2.0", workName));
        UpdateLayout.WriteAtomic(layout.AttemptPath, new { version = "0.2.0", workDirectory = workName });

        var updater = new InstallationUpdater(layout, profile: null);
        var oldState = new InstallationState("0.1.0");

        using (var lockStream = new FileStream(candidateExe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(updater.Recover(oldState));
            Assert.Equal(originalLauncherHash, UpdatePackage.HashFile(layout.Launcher));
            Assert.True(File.Exists(layout.AttemptPath));
        }

        Assert.True(updater.Recover(oldState));
        Assert.False(Directory.Exists(candidateDir));
        Assert.False(File.Exists(layout.AttemptPath));
        Assert.False(File.Exists(layout.PendingPath));
        Assert.Equal(expectedHashes, userFiles.Select(UpdatePackage.HashFile).ToArray());
    }

    [Fact]
    public void UpdateJsonContext_RoundTripsInstallationStatePendingUpdateAndManifest()
    {
        var layout = PrepareLayout("json-ctx", "0.1.1");
        var state = new InstallationState("0.1.1", "0.1.0", ["0.0.9"]);
        layout.WriteState(state);
        var loadedState = UpdateLayout.Read<InstallationState>(layout.StatePath);
        Assert.NotNull(loadedState);
        Assert.Equal("0.1.1", loadedState!.Current);
        Assert.Equal("0.1.0", loadedState.Previous);
        Assert.NotNull(loadedState.Obsolete);
        Assert.Equal(["0.0.9"], loadedState.Obsolete!);

        var pending = new PendingUpdate("0.2.0", "stage-0123456789abcdef0123456789abcdef");
        layout.WritePending(pending);
        var loadedPending = UpdateLayout.Read<PendingUpdate>(layout.PendingPath);
        Assert.NotNull(loadedPending);
        Assert.Equal("0.2.0", loadedPending!.Version);
        Assert.Equal(pending.WorkDirectory, loadedPending.WorkDirectory);

        var manifest = new UpdateManifest(
            "AINovelGarden",
            "ruminar/AINovelGarden",
            "0.2.0",
            "win-x64",
            "AINovelGarden-0.2.0-win-x64.zip",
            2048,
            new string('f', 64));
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(manifest, UpdatePackage.Json);
        var roundTripped = JsonSerializer.Deserialize<UpdateManifest>(raw, UpdatePackage.Json);
        Assert.Equal(manifest, roundTripped);
    }

    private UpdateLayout PrepareLayout(string name, string version)
    {
        var layout = new UpdateLayout(Path.Combine(_rootTempDir, name));
        Directory.CreateDirectory(layout.VersionDirectory(version));
        Directory.CreateDirectory(layout.UpdateDirectory);
        File.WriteAllText(layout.Launcher, "original-launcher-exe");
        File.WriteAllText(layout.ApplicationPath(version), "original-app-exe");
        layout.WriteState(new InstallationState(version));
        return layout;
    }

    private static byte[] CreateValidUpdateZipBytes(string version)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            string prefix = $"app/versions/{version}/";
            WriteZipEntry(zip, "AINovelGarden.exe", "launcher-bytes");
            WriteZipEntry(zip, "README.md", "# AINovelGarden");
            WriteZipEntry(zip, "LICENSE", "GPL-3.0-only");
            WriteZipEntry(zip, prefix + "AINovelGarden.exe", "app-exe");
            WriteZipEntry(zip, prefix + "AINovelGarden.dll", "app-dll");
            WriteZipEntry(zip, prefix + "AINovelGarden.runtimeconfig.json", "{}");
            WriteZipEntry(zip, prefix + "AINovelGarden.deps.json", "{}");
            WriteZipEntry(zip, prefix + "AINovelGarden.Update.dll", "update-dll");
            WriteZipEntry(zip, prefix + ".package-files.json", """["AINovelGarden.exe","AINovelGarden.dll"]""");
        }
        return ms.ToArray();
    }

    private static void WriteZipEntry(ZipArchive zip, string path, string content)
    {
        using var s = zip.CreateEntry(path).Open();
        s.Write(Encoding.UTF8.GetBytes(content));
    }

    private static string WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class MockGitHubHandler(
        UpdateProfile profile,
        Dictionary<string, byte[]> files,
        string tag,
        bool prerelease = false,
        bool corruptZip = false,
        bool foreignRedirect = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com" && uri.AbsolutePath == $"/repos/{profile.Repository}/releases/latest")
            {
                string metadata = JsonSerializer.Serialize(new
                {
                    draft = false,
                    prerelease,
                    tag_name = tag,
                    body = "Release notes for AINovelGarden test",
                    assets = files.Select(file => new
                    {
                        name = file.Key,
                        size = file.Value.Length,
                        state = "uploaded",
                        digest = "sha256:" + Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant()
                    })
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(metadata, Encoding.UTF8, "application/json")
                });
            }

            string name = Path.GetFileName(uri.AbsolutePath);
            if (uri.Host == "github.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri($"https://{(foreignRedirect ? "example.invalid" : "release-assets.githubusercontent.com")}/{name}");
                return Task.FromResult(redirect);
            }

            if (uri.Host != "release-assets.githubusercontent.com" || !files.TryGetValue(name, out byte[]? asset))
            {
                throw new InvalidOperationException($"Unexpected request: {uri}");
            }

            if (corruptZip && name.EndsWith(".zip", StringComparison.Ordinal))
            {
                asset = asset.ToArray();
                asset[0] ^= 1;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(asset) });
        }
    }
}
