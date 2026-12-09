#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Xml;

namespace SE_HardwareInserter.Core.Preferences
{
    /// <summary>
    /// Carpeta de librería por defecto definida por la instalación en <c>defaults.json</c>, junto a
    /// las DLL del add-in. La ruta admite variables de entorno (<c>%USERPROFILE%</c>) para que cada
    /// usuario obtenga la suya; la ruta concreta pertenece a la instalación, no al código.
    /// </summary>
    public static class LibraryDefaults
    {
        /// <summary>Nombre del archivo de valores por defecto de la instalación.</summary>
        public const string FileName = "defaults.json";

        /// <summary>Propiedad del diámetro nominal cuando la instalación no define otra.</summary>
        public const string DefaultDiameterPropertyName = "d";

        /// <summary>Ruta de <c>defaults.json</c> junto al ensamblado Core instalado.</summary>
        public static string GetDefaultsFilePath()
        {
            var directory = Path.GetDirectoryName(typeof(LibraryDefaults).Assembly.Location) ?? string.Empty;
            return Path.Combine(directory, FileName);
        }

        /// <summary>
        /// Lee la carpeta por defecto y expande sus variables de entorno. Devuelve null si el archivo
        /// no existe, es ilegible o no define una ruta absoluta; no comprueba que la carpeta exista.
        /// </summary>
        public static string? ReadDefaultRootPath(string defaultsFilePath)
        {
            if (string.IsNullOrWhiteSpace(defaultsFilePath) || !File.Exists(defaultsFilePath)) return null;

            try
            {
                DefaultsDocument? document;
                using (var stream = new FileStream(defaultsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    document = new DataContractJsonSerializer(typeof(DefaultsDocument)).ReadObject(stream)
                        as DefaultsDocument;
                }

                var configured = document?.DefaultRootPath;
                if (string.IsNullOrWhiteSpace(configured)) return null;

                var expanded = Environment.ExpandEnvironmentVariables(configured!.Trim());
                return expanded.IndexOf('%') < 0 && Path.IsPathRooted(expanded)
                    ? Path.GetFullPath(expanded)
                    : null;
            }
            catch (Exception exception) when (
                exception is IOException ||
                exception is UnauthorizedAccessException ||
                exception is SecurityException ||
                exception is SerializationException ||
                exception is XmlException ||
                exception is ArgumentException ||
                exception is NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Nombres de las propiedades personalizadas del archivo de hardware que contienen su
        /// diámetro nominal, por orden de preferencia. Sin configuración válida es <c>d</c>, el
        /// símbolo normalizado del diámetro nominal de rosca.
        /// </summary>
        public static IReadOnlyList<string> ReadDiameterPropertyNames(string defaultsFilePath)
        {
            var fallback = new[] { DefaultDiameterPropertyName };
            if (string.IsNullOrWhiteSpace(defaultsFilePath) || !File.Exists(defaultsFilePath)) return fallback;

            try
            {
                DefaultsDocument? document;
                using (var stream = new FileStream(defaultsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    document = new DataContractJsonSerializer(typeof(DefaultsDocument)).ReadObject(stream)
                        as DefaultsDocument;
                }

                var names = (document?.DiameterPropertyNames ?? Array.Empty<string>())
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Select(name => name.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return names.Length > 0 ? names : fallback;
            }
            catch (Exception exception) when (
                exception is IOException ||
                exception is UnauthorizedAccessException ||
                exception is SecurityException ||
                exception is SerializationException ||
                exception is XmlException ||
                exception is ArgumentException ||
                exception is NotSupportedException)
            {
                return fallback;
            }
        }

        /// <summary>
        /// Si el add-in debe buscar versiones nuevas en GitHub. Solo <c>"checkForUpdates": false</c>
        /// lo desactiva; sin archivo, sin el campo o con un archivo ilegible se busca.
        /// </summary>
        public static bool ReadCheckForUpdates(string defaultsFilePath)
        {
            if (string.IsNullOrWhiteSpace(defaultsFilePath) || !File.Exists(defaultsFilePath)) return true;

            try
            {
                DefaultsDocument? document;
                using (var stream = new FileStream(defaultsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    document = new DataContractJsonSerializer(typeof(DefaultsDocument)).ReadObject(stream)
                        as DefaultsDocument;
                }
                return document?.CheckForUpdates != false;
            }
            catch (Exception exception) when (
                exception is IOException ||
                exception is UnauthorizedAccessException ||
                exception is SecurityException ||
                exception is SerializationException ||
                exception is XmlException ||
                exception is ArgumentException ||
                exception is NotSupportedException)
            {
                return true;
            }
        }

        /// <summary>
        /// Elige la carpeta inicial: la guardada por el usuario si existe; si no, la de la
        /// instalación si existe; si no, ninguna.
        /// </summary>
        public static string? ResolveInitialRoot(string? savedRootPath, string? defaultRootPath)
        {
            if (!string.IsNullOrWhiteSpace(savedRootPath) && Directory.Exists(savedRootPath)) return savedRootPath;
            if (!string.IsNullOrWhiteSpace(defaultRootPath) && Directory.Exists(defaultRootPath)) return defaultRootPath;
            return null;
        }

        [DataContract]
        private sealed class DefaultsDocument
        {
            [DataMember(Name = "defaultRootPath", Order = 1)]
            public string? DefaultRootPath { get; set; }

            [DataMember(Name = "diameterPropertyNames", Order = 2)]
            public string[]? DiameterPropertyNames { get; set; }

            [DataMember(Name = "checkForUpdates", Order = 3)]
            public bool? CheckForUpdates { get; set; }
        }
    }
}
