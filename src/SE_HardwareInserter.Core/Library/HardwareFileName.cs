using System;
using System.IO;
using System.Linq;
using SE_HardwareInserter.Core.Localization;

namespace SE_HardwareInserter.Core.Library
{
    /// <summary>Valida el nombre que el usuario da a la copia del hardware en la carpeta <c>Hardware</c>.</summary>
    public static class HardwareFileName
    {
        private static readonly string[] ReservedNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>
        /// Devuelve el nombre de archivo <c>.par</c> para <paramref name="requested"/>, con o sin
        /// extensión. Lanza <see cref="ArgumentException"/> con un mensaje para el usuario si no es válido.
        /// </summary>
        public static string Normalize(string requested)
        {
            var name = (requested ?? string.Empty).Trim();
            if (name.EndsWith(".par", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 4).TrimEnd();
            }

            if (name.Length == 0)
            {
                throw new ArgumentException(
                    L10n.T("Type a name for the hardware file.", "Escriba un nombre para el archivo de hardware.", "Typ een naam voor het hardwarebestand.", "Taip nama untuk fail perkakasan."),
                    nameof(requested));
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("/") || name.Contains("\\"))
            {
                throw new ArgumentException(
                    L10n.T(
                        "The name cannot contain \\ / : * ? \" < > | or control characters.",
                        "El nombre no puede contener \\ / : * ? \" < > | ni caracteres de control.",
                        "De naam mag geen \\ / : * ? \" < > | of besturingstekens bevatten.",
                        "Nama tidak boleh mengandungi \\ / : * ? \" < > | atau aksara kawalan."),
                    nameof(requested));
            }
            if (name.EndsWith(".", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    L10n.T(
                        "The name cannot start or end with a period.",
                        "El nombre no puede empezar ni terminar en punto.",
                        "De naam mag niet met een punt beginnen of eindigen.",
                        "Nama tidak boleh bermula atau berakhir dengan titik."),
                    nameof(requested));
            }

            var stem = name.Split('.')[0].Trim();
            if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    L10n.T($"“{name}” is a name reserved by Windows.", $"«{name}» es un nombre reservado de Windows.", $"„{name}” is een door Windows gereserveerde naam.", $"“{name}” ialah nama yang dikhaskan oleh Windows."),
                    nameof(requested));
            }
            if (name.Length > 200)
            {
                throw new ArgumentException(
                    L10n.T("The name is too long.", "El nombre es demasiado largo.", "De naam is te lang.", "Nama terlalu panjang."),
                    nameof(requested));
            }

            return name + ".par";
        }
    }
}
