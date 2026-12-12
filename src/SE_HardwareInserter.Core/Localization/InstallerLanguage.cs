using System;
using System.Globalization;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace SE_HardwareInserter.Core.Localization
{
    /// <summary>
    /// Idioma que el usuario eligió en el instalador. Inno Setup lo guarda en la clave de
    /// desinstalación con el nombre de <c>[Languages]</c> (<c>english</c>, <c>spanish</c>,
    /// <c>dutch</c>, <c>malay</c>) y lo reutiliza al actualizar. Sin instalador (registro de desarrollo) o con un nombre desconocido
    /// decide el idioma de Windows.
    /// </summary>
    public static class InstallerLanguage
    {
        // El AppId es el de installer/SE_HardwareInserter.iss; la instalación es por usuario.
        private const string UninstallKey =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B7C6B2E-9C7D-4B2E-9E2B-6F5F6F5A1B3B}_is1";

        private const string ValueName = "Inno Setup: Language";
        private const string EnglishName = "english";
        private const string SpanishName = "spanish";
        private const string DutchName = "dutch";
        private const string MalayName = "malay";

        /// <summary>Nombre del idioma en el instalador, para su parámetro <c>/LANG</c>.</summary>
        public static string NameOf(UiLanguage language) =>
            language switch
            {
                UiLanguage.Spanish => SpanishName,
                UiLanguage.Dutch => DutchName,
                UiLanguage.Malay => MalayName,
                _ => EnglishName,
            };

        /// <summary>Nombre del idioma guardado por el instalador; null si no hay o no se puede leer.</summary>
        public static string? Read()
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                using var key = root.OpenSubKey(UninstallKey);
                return key?.GetValue(ValueName) as string;
            }
            catch (Exception exception) when (
                exception is SecurityException ||
                exception is UnauthorizedAccessException ||
                exception is IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// Idioma de la interfaz: el del instalador si es uno de los conocidos; si no, el de Windows
        /// si es español, neerlandés o malayo, e inglés en cualquier otro caso.
        /// </summary>
        public static UiLanguage Resolve(string? installerLanguage, CultureInfo windowsUiCulture)
        {
            if (windowsUiCulture == null) throw new ArgumentNullException(nameof(windowsUiCulture));

            var name = installerLanguage?.Trim();
            if (string.Equals(name, EnglishName, StringComparison.OrdinalIgnoreCase)) return UiLanguage.English;
            if (string.Equals(name, SpanishName, StringComparison.OrdinalIgnoreCase)) return UiLanguage.Spanish;
            if (string.Equals(name, DutchName, StringComparison.OrdinalIgnoreCase)) return UiLanguage.Dutch;
            if (string.Equals(name, MalayName, StringComparison.OrdinalIgnoreCase)) return UiLanguage.Malay;

            // El indonesio (id) no se trata como malayo: son idiomas distintos.
            switch (windowsUiCulture.TwoLetterISOLanguageName.ToLowerInvariant())
            {
                case "es": return UiLanguage.Spanish;
                case "nl": return UiLanguage.Dutch;
                case "ms": return UiLanguage.Malay;
                default: return UiLanguage.English;
            }
        }
    }
}
