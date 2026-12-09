using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using SE_HardwareInserter.Core.Updates;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public sealed class UpdateClientTests : IDisposable
    {
        private static readonly byte[] InstallerBytes = Encoding.ASCII.GetBytes("instalador de prueba");
        private readonly string _root;

        public UpdateClientTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "se-hi-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Fact]
        public void Parse_ManifiestoValido_LeeVersionTagYHash()
        {
            var manifest = Parse("{\"version\":\"1.0.5\",\"tag\":\"1.0.5\",\"sha256\":\"" + Sha(InstallerBytes).ToUpperInvariant() + "\"}");

            manifest.Version.Should().Be(new Version(1, 0, 5));
            manifest.Tag.Should().Be("1.0.5");
            manifest.Sha256.Should().Be(Sha(InstallerBytes));
            manifest.InstallerFileName.Should().Be("SE_HardwareInserterSetup-1.0.5.exe");
        }

        [Fact]
        public void Parse_FormatoDeNewUpdateManifest_SeLee()
        {
            var json = "{\r\n  \"version\": \"1.2.3\",\r\n  \"tag\": \"1.2.3\",\r\n  \"sha256\": \"" + Sha(InstallerBytes) + "\"\r\n}\r\n";

            Parse(json).VersionText.Should().Be("1.2.3");
        }

        [Fact]
        public void Parse_TagConV_DeReleaseFirmada_SeAcepta()
        {
            Parse("{\"version\":\"2.1.0\",\"tag\":\"v2.1.0\",\"sha256\":\"" + Sha(InstallerBytes) + "\"}")
                .Tag.Should().Be("v2.1.0");
        }

        [Theory]
        [InlineData("{\"tag\":\"1.0.5\",\"sha256\":\"%SHA%\"}")]
        [InlineData("{\"version\":\"1.0.5-beta\",\"tag\":\"1.0.5-beta\",\"sha256\":\"%SHA%\"}")]
        [InlineData("{\"version\":\"1.0.5\",\"tag\":\"1.0.6\",\"sha256\":\"%SHA%\"}")]
        [InlineData("{\"version\":\"1.0.5\",\"tag\":\"../../evil\",\"sha256\":\"%SHA%\"}")]
        [InlineData("{\"version\":\"1.0.5\",\"tag\":\"1.0.5\",\"sha256\":\"abc\"}")]
        [InlineData("no es json")]
        public void Parse_ManifiestoInvalido_LanzaFormatException(string json)
        {
            Action action = () => Parse(json.Replace("%SHA%", Sha(InstallerBytes)));

            action.Should().Throw<FormatException>();
        }

        [Theory]
        [InlineData("1.0.5", "1.0.4.0", true)]
        [InlineData("1.1", "1.0.9.0", true)]
        [InlineData("1.0.4", "1.0.4.0", false)]
        [InlineData("1.0.3", "1.0.4.0", false)]
        [InlineData("1.0.4", "1.0.0", true)]
        public void IsNewer_ComparaSinContarLosComponentesQueFaltan(string candidate, string current, bool expected)
        {
            UpdateClient.IsNewer(new Version(candidate), new Version(current)).Should().Be(expected);
        }

        [Fact]
        public void Uris_SeConstruyenDesdeElTagEnLasReleasesDelRepositorio()
        {
            var manifest = Parse("{\"version\":\"1.0.5\",\"tag\":\"v1.0.5\",\"sha256\":\"" + Sha(InstallerBytes) + "\"}");

            UpdateClient.ManifestUri.ToString().Should().Be(
                "https://github.com/" + UpdateClient.Repository + "/releases/latest/download/latest.json");
            UpdateClient.InstallerUri(manifest).ToString().Should().Be(
                "https://github.com/" + UpdateClient.Repository + "/releases/download/v1.0.5/SE_HardwareInserterSetup-1.0.5.exe");
            UpdateClient.ReleasePageUri(manifest).ToString().Should().Be(
                "https://github.com/" + UpdateClient.Repository + "/releases/tag/v1.0.5");
        }

        [Fact]
        public async Task FindNewerAsync_DevuelveSoloUnaVersionPosterior()
        {
            var client = ClientServing(ManifestJson("1.0.5"));

            (await client.FindNewerAsync(new Version(1, 0, 4, 0), CancellationToken.None)).Should().NotBeNull();
            (await client.FindNewerAsync(new Version(1, 0, 5, 0), CancellationToken.None)).Should().BeNull();
        }

        [Fact]
        public async Task DownloadInstallerAsync_HashCorrecto_DejaElInstaladorConSuNombre()
        {
            var requested = new List<Uri>();
            var client = ClientServing(ManifestJson("1.0.5"), requested);
            var manifest = await client.FindNewerAsync(new Version(1, 0, 4), CancellationToken.None);

            var path = await client.DownloadInstallerAsync(manifest!, _root, CancellationToken.None);

            path.Should().Be(Path.Combine(_root, "SE_HardwareInserterSetup-1.0.5.exe"));
            File.ReadAllBytes(path).Should().Equal(InstallerBytes);
            requested.Last().Should().Be(UpdateClient.InstallerUri(manifest!));
            Directory.EnumerateFiles(_root).Should().HaveCount(1);
        }

        [Fact]
        public async Task DownloadInstallerAsync_HashDistinto_DescartaLaDescarga()
        {
            var otherHash = new string('0', 64);
            var client = ClientServing("{\"version\":\"1.0.5\",\"tag\":\"1.0.5\",\"sha256\":\"" + otherHash + "\"}");
            var manifest = await client.FindNewerAsync(new Version(1, 0, 4), CancellationToken.None);

            Func<Task> action = () => client.DownloadInstallerAsync(manifest!, _root, CancellationToken.None);

            await action.Should().ThrowAsync<InvalidDataException>();
            Directory.EnumerateFiles(_root).Should().BeEmpty();
        }

        private static UpdateManifest Parse(string json)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                return UpdateManifest.Parse(stream);
            }
        }

        private static string ManifestJson(string version) =>
            "{\"version\":\"" + version + "\",\"tag\":\"" + version + "\",\"sha256\":\"" + Sha(InstallerBytes) + "\"}";

        private static UpdateClient ClientServing(string manifestJson, List<Uri>? requested = null)
        {
            return new UpdateClient((uri, _) =>
            {
                requested?.Add(uri);
                var bytes = uri == UpdateClient.ManifestUri ? Encoding.UTF8.GetBytes(manifestJson) : InstallerBytes;
                return Task.FromResult<Stream>(new MemoryStream(bytes));
            });
        }

        private static string Sha(byte[] bytes)
        {
            using (var sha256 = SHA256.Create())
            {
                return string.Concat(sha256.ComputeHash(bytes).Select(value => value.ToString("x2")));
            }
        }
    }
}
