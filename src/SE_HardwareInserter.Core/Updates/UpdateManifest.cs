using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace SE_HardwareInserter.Core.Updates
{
    /// <summary>
    /// Contenido de <c>latest.json</c>, que acompaña al instalador en cada release: versión, tag de
    /// la release y SHA-256 del instalador. La dirección de descarga no viene en el archivo: se
    /// construye a partir del tag para que el manifiesto no pueda apuntar a otro sitio.
    /// </summary>
    public sealed class UpdateManifest
    {
        private static readonly Regex VersionPattern = new Regex(@"^\d{1,5}(\.\d{1,5}){1,3}$", RegexOptions.CultureInvariant);
        private static readonly Regex Sha256Pattern = new Regex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

        private UpdateManifest(string versionText, string tag, string sha256)
        {
            VersionText = versionText;
            Version = new Version(versionText);
            Tag = tag;
            Sha256 = sha256;
        }

        /// <summary>Versión tal como se publica (<c>1.0.5</c>).</summary>
        public string VersionText { get; }

        /// <summary>Versión para comparar.</summary>
        public Version Version { get; }

        /// <summary>Tag de la release: la versión, o la versión con <c>v</c> delante en las firmadas.</summary>
        public string Tag { get; }

        /// <summary>SHA-256 del instalador, en hexadecimal minúscula.</summary>
        public string Sha256 { get; }

        /// <summary>Nombre del instalador publicado en la release.</summary>
        public string InstallerFileName => "SE_HardwareInserterSetup-" + VersionText + ".exe";

        /// <summary>
        /// Lee y valida el manifiesto. Lanza <see cref="FormatException"/> si no es JSON válido, falta
        /// un campo o la versión, el tag o el hash no tienen el formato esperado.
        /// </summary>
        public static UpdateManifest Parse(Stream json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));

            ManifestDocument? document;
            try
            {
                document = new DataContractJsonSerializer(typeof(ManifestDocument)).ReadObject(json) as ManifestDocument;
            }
            catch (Exception exception) when (exception is SerializationException || exception is XmlException)
            {
                throw new FormatException("El manifiesto de actualización no es JSON válido.", exception);
            }

            var version = document?.Version?.Trim() ?? string.Empty;
            var tag = document?.Tag?.Trim() ?? string.Empty;
            var sha256 = document?.Sha256?.Trim() ?? string.Empty;
            if (!VersionPattern.IsMatch(version))
            {
                throw new FormatException("El manifiesto de actualización no tiene una versión válida.");
            }
            if (!string.Equals(tag, version, StringComparison.Ordinal) &&
                !string.Equals(tag, "v" + version, StringComparison.Ordinal))
            {
                throw new FormatException("El tag del manifiesto de actualización no corresponde a su versión.");
            }
            if (!Sha256Pattern.IsMatch(sha256))
            {
                throw new FormatException("El manifiesto de actualización no tiene un SHA-256 válido.");
            }
            return new UpdateManifest(version, tag, sha256.ToLowerInvariant());
        }

        [DataContract]
        private sealed class ManifestDocument
        {
            [DataMember(Name = "version", Order = 1)]
            public string? Version { get; set; }

            [DataMember(Name = "tag", Order = 2)]
            public string? Tag { get; set; }

            [DataMember(Name = "sha256", Order = 3)]
            public string? Sha256 { get; set; }
        }
    }
}
