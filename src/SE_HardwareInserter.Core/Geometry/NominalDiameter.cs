using System.Globalization;
using System.Text;

namespace SE_HardwareInserter.Core.Geometry
{
    /// <summary>Interpreta el diámetro nominal escrito en una propiedad del archivo de hardware.</summary>
    public static class NominalDiameter
    {
        private const double MaximumDiameterMm = 1000.0;

        /// <summary>
        /// Devuelve el diámetro en milímetros de textos como <c>16.000</c>, <c>16,5</c>, <c>M16</c>
        /// o <c>Ø16 mm</c>; null si el texto no empieza por un número positivo.
        /// </summary>
        public static double? TryParse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            var trimmed = text!.Trim();
            var start = 0;
            if (trimmed[0] == 'M' || trimmed[0] == 'm' || trimmed[0] == 'Ø' || trimmed[0] == 'ø')
            {
                start = 1;
            }

            var digits = new StringBuilder();
            var hasSeparator = false;
            for (var index = start; index < trimmed.Length; index++)
            {
                var character = trimmed[index];
                if (character >= '0' && character <= '9')
                {
                    digits.Append(character);
                }
                else if ((character == '.' || character == ',') && !hasSeparator && digits.Length > 0)
                {
                    hasSeparator = true;
                    digits.Append('.');
                }
                else if (character == ' ' && digits.Length == 0)
                {
                    continue;
                }
                else
                {
                    break;
                }
            }

            if (digits.Length == 0) return null;
            if (!double.TryParse(
                    digits.ToString(),
                    NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out var value))
            {
                return null;
            }
            return value > 0 && value <= MaximumDiameterMm ? value : (double?)null;
        }
    }
}
