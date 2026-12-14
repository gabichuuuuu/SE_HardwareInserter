using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SE_HardwareInserter.Core.Localization;

namespace SE_HardwareInserter.Core.Updates
{
    /// <summary>
    /// Busca en las releases de GitHub una versión más nueva del add-in y descarga su instalador
    /// comprobando el SHA-256 publicado en <c>latest.json</c>. Solo descarga de la release de este
    /// repositorio y no envía datos del equipo ni del usuario: la petición lleva un User-Agent
    /// genérico con la versión del add-in.
    /// </summary>
    public sealed class UpdateClient
    {
        /// <summary>Repositorio de GitHub cuyas releases se consultan.</summary>
        public const string Repository = "gabichuuuuu/SE_HardwareInserter";

        private const string GitHubRoot = "https://github.com/" + Repository + "/releases/";

        /// <summary>Manifiesto de la release marcada como la última.</summary>
        public static readonly Uri ManifestUri = new Uri(GitHubRoot + "latest/download/latest.json");

        private static readonly Lazy<HttpClient> SharedHttp = new Lazy<HttpClient>(CreateHttpClient);

        private readonly Func<Uri, CancellationToken, Task<Stream>> _open;

        /// <summary>Cliente que descarga de GitHub por HTTPS.</summary>
        public UpdateClient()
            : this(OpenWithHttpAsync)
        {
        }

        /// <summary>Para pruebas: <paramref name="open"/> sustituye a la descarga real.</summary>
        internal UpdateClient(Func<Uri, CancellationToken, Task<Stream>> open)
        {
            _open = open ?? throw new ArgumentNullException(nameof(open));
        }

        /// <summary>Página de la release, con sus notas.</summary>
        public static Uri ReleasePageUri(UpdateManifest manifest) =>
            new Uri(GitHubRoot + "tag/" + Uri.EscapeDataString(manifest.Tag));

        /// <summary>Instalador de la release, construido a partir del tag validado.</summary>
        public static Uri InstallerUri(UpdateManifest manifest) =>
            new Uri(GitHubRoot + "download/" + Uri.EscapeDataString(manifest.Tag) + "/" + manifest.InstallerFileName);

        /// <summary>
        /// Versión instalada, de la versión de archivo de Core (la de la release; la del ensamblado
        /// queda fija en 1.0.0.0 por el registro COM).
        /// </summary>
        public static Version CurrentVersion()
        {
            var text = FileVersionInfo.GetVersionInfo(typeof(UpdateClient).Assembly.Location).FileVersion;
            return Version.TryParse(text, out var version) ? version : new Version(0, 0);
        }

        /// <summary>Si <paramref name="candidate"/> es posterior; los componentes que faltan cuentan como 0.</summary>
        public static bool IsNewer(Version candidate, Version current)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            if (current == null) throw new ArgumentNullException(nameof(current));
            return Normalize(candidate) > Normalize(current);
        }

        /// <summary>
        /// Devuelve el manifiesto de la última release si es más nueva que <paramref name="current"/>;
        /// si no, null. Los fallos de red o de formato se propagan para que el llamador los registre.
        /// </summary>
        public async Task<UpdateManifest?> FindNewerAsync(Version current, CancellationToken cancellationToken)
        {
            UpdateManifest manifest;
            using (var stream = await _open(ManifestUri, cancellationToken).ConfigureAwait(false))
            {
                manifest = UpdateManifest.Parse(stream);
            }
            return IsNewer(manifest.Version, current) ? manifest : null;
        }

        /// <summary>
        /// Descarga el instalador a <paramref name="directory"/> y comprueba su SHA-256. Si no
        /// coincide, lo borra y lanza <see cref="InvalidDataException"/>: nunca deja un instalador
        /// sin verificar con el nombre final.
        /// </summary>
        public async Task<string> DownloadInstallerAsync(
            UpdateManifest manifest,
            string directory,
            CancellationToken cancellationToken)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Falta la carpeta de descarga.", nameof(directory));

            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, manifest.InstallerFileName);
            var partial = path + ".download";
            try
            {
                using (var source = await _open(InstallerUri(manifest), cancellationToken).ConfigureAwait(false))
                using (var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await source.CopyToAsync(target, 81920, cancellationToken).ConfigureAwait(false);
                }

                if (!string.Equals(ComputeSha256(partial), manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(L10n.T(
                        "The downloaded installer does not match the published one (SHA-256); it was discarded.",
                        "El instalador descargado no coincide con el publicado (SHA-256); se ha descartado.",
                        "Het gedownloade installatieprogramma komt niet overeen met het gepubliceerde (SHA-256); het is verwijderd.",
                        "Pemasang yang dimuat turun tidak sepadan dengan yang diterbitkan (SHA-256); ia telah dibuang."));
                }

                if (File.Exists(path)) File.Delete(path);
                File.Move(partial, path);
                return path;
            }
            finally
            {
                try
                {
                    if (File.Exists(partial)) File.Delete(partial);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    // La limpieza no debe ocultar el error original.
                }
            }
        }

        private static Version Normalize(Version version) =>
            new Version(
                version.Major,
                version.Minor,
                Math.Max(version.Build, 0),
                Math.Max(version.Revision, 0));

        private static string ComputeSha256(string filePath)
        {
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha256 = SHA256.Create())
            {
                var bytes = sha256.ComputeHash(stream);
                var builder = new StringBuilder(bytes.Length * 2);
                foreach (var value in bytes) builder.Append(value.ToString("x2"));
                return builder.ToString();
            }
        }

        private static async Task<Stream> OpenWithHttpAsync(Uri uri, CancellationToken cancellationToken)
        {
            var response = await SharedHttp.Value
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            try
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        private static HttpClient CreateHttpClient()
        {
            // Solid Edge u otro add-in pueden haber fijado protocolos antiguos para todo el proceso;
            // solo se añade TLS 1.2 si se fijaron y falta, para no quitar TLS 1.3 al valor del sistema.
            var protocols = ServicePointManager.SecurityProtocol;
            if (protocols != SecurityProtocolType.SystemDefault && (protocols & SecurityProtocolType.Tls12) == 0)
            {
                ServicePointManager.SecurityProtocol = protocols | SecurityProtocolType.Tls12;
            }

            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = true,
                // Proxy del sistema con la sesión de Windows, como el navegador en una red corporativa.
                DefaultProxyCredentials = CredentialCache.DefaultCredentials,
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SE_HardwareInserter/" + Normalize(CurrentVersion()).ToString(3));
            return client;
        }
    }
}
