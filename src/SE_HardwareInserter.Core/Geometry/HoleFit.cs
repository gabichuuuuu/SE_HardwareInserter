namespace SE_HardwareInserter.Core.Geometry
{
    /// <summary>
    /// Regla única de encaje entre un agujero y el diámetro de un tornillo. La usan el filtro de
    /// la librería y el clasificador geométrico, para que lo ofrecido sea lo que después se acepta.
    /// </summary>
    public static class HoleFit
    {
        /// <summary>Holgura admitida por encima del diámetro del agujero.</summary>
        public const double DiameterToleranceMm = 0.05;

        /// <summary>
        /// Relación mínima entre el diámetro del tornillo y el del agujero: los agujeros de paso de
        /// la serie basta de ISO 273 miden unas 1,25 veces el nominal (M8: 10 mm; M2, el más
        /// holgado en proporción, 2,6 mm, que entra por la tolerancia). Así un agujero de 13 mm
        /// ofrece M12 y no M10.
        /// </summary>
        public const double MinimumDiameterRatio = 0.8;

        // Absorbe los límites exactos (M8 en 10 mm) y las métricas pequeñas (M2 en 2,6 mm).
        private const double RatioToleranceMm = 0.1;

        /// <summary>True si un tornillo de ese diámetro entra en el agujero sin quedar demasiado holgado.</summary>
        public static bool Fits(double holeDiameterMm, double fastenerDiameterMm)
        {
            if (!(holeDiameterMm > 0) || !(fastenerDiameterMm > 0) ||
                double.IsInfinity(holeDiameterMm) || double.IsInfinity(fastenerDiameterMm))
            {
                return false;
            }
            return fastenerDiameterMm >= (holeDiameterMm * MinimumDiameterRatio) - RatioToleranceMm
                && fastenerDiameterMm <= holeDiameterMm + DiameterToleranceMm;
        }
    }
}
