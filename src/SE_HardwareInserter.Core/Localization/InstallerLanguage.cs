using System;
using System.Globalization;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace SE_HardwareInserter.Core.Localization
{
    /// <summary>
    /// Idioma que el usuario eligió en el instalador. Inno Setup lo guarda en la clave de
    /// desinstalación con el nombre de <c>[Languages]</c> (<c>english</c>, <c>spanish</c>) y lo
    /// reutiliza al actualizar. Sin instalador (registro de desarrollo) o con un nombre desconocido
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

        /// <summary>Nombre del idioma en el instalador, para su parámetro <c>/LANG</c>.</summary>
        public static string NameOf(UiLanguage language) =>
            language == UiLanguage.Spanish ? SpanishName : EnglishName;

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
        /// Idioma de la interfaz: el del instalador si es uno de los dos conocidos; si no, español
        /// cuando Windows está en español e inglés en cualquier otro caso.
        /// </summary>
        public static UiLanguage Resolve(string? installerLanguage, CultureInfo windowsUiCulture)
        {
            if (windowsUiCulture == null) throw new ArgumentNullException(nameof(windowsUiCulture));

            var name = installerLanguage?.Trim();
            if (string.Equals(name, SpanishName, StringComparison.OrdinalIgnoreCase)) return UiLanguage.Spanish;
            if (string.Equals(name, EnglishName, StringComparison.OrdinalIgnoreCase)) return UiLanguage.English;

            return string.Equals(windowsUiCulture.TwoLetterISOLanguageName, "es", StringComparison.OrdinalIgnoreCase)
                ? UiLanguage.Spanish
                : UiLanguage.English;
        }
    }
}
