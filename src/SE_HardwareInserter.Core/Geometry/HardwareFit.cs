using System;

namespace SE_HardwareInserter.Core.Geometry
{
    /// <summary>Lo que el usuario seleccionó en el ensamblaje para colocar hardware.</summary>
    public enum FitTargetKind
    {
        /// <summary>Agujero de paso: lleva tornillo.</summary>
        ClearanceHole,

        /// <summary>Agujero roscado: lleva tornillo de su rosca.</summary>
        TappedHole,

        /// <summary>Vástago o rosca exterior: lleva tuerca o arandela.</summary>
        Shaft,
    }

    /// <summary>Forma de una pieza de la librería, deducida de su geometría.</summary>
    public enum HardwareKind
    {
        /// <summary>No pudo leerse o no es inequívoca.</summary>
        Unknown,

        /// <summary>Con vástago: tornillo, espárrago o pasador.</summary>
        Bolt,

        /// <summary>Con taladro y sin vástago: tuerca o arandela.</summary>
        Ring,
    }

    /// <summary>
    /// Regla de encaje entre lo seleccionado y el hardware de la librería: el tipo debe
    /// corresponder (tornillos en agujeros, tuercas y arandelas en vástagos) y el diámetro nominal
    /// del hardware debe entrar.
    /// </summary>
    public static class HardwareFit
    {
        /// <summary>Holgura admitida entre la rosca de un agujero y el nominal del tornillo.</summary>
        public const double ThreadToleranceMm = 0.05;

        /// <summary>
        /// Relación mínima entre el vástago medido y el nominal de la tuerca: un vástago modelado
        /// al diámetro de flanco o al menor de la rosca sigue aceptando la tuerca de su métrica.
        /// </summary>
        public const double MinimumShaftRatio = 0.85;

        /// <summary>Tipo de hardware que corresponde a lo seleccionado.</summary>
        public static HardwareKind KindFor(FitTargetKind target) =>
            target == FitTargetKind.Shaft ? HardwareKind.Ring : HardwareKind.Bolt;

        /// <summary>True si un hardware de ese tipo y diámetro nominal entra en lo seleccionado.</summary>
        public static bool Fits(FitTargetKind target, double targetDiameterMm, HardwareKind kind, double nominalMm)
        {
            if (kind != KindFor(target)) return false;
            return FitsSize(target, targetDiameterMm, nominalMm);
        }

        /// <summary>True si el diámetro nominal entra, sin mirar el tipo.</summary>
        public static bool FitsSize(FitTargetKind target, double targetDiameterMm, double nominalMm)
        {
            if (!IsPositiveFinite(targetDiameterMm) || !IsPositiveFinite(nominalMm)) return false;
            switch (target)
            {
                case FitTargetKind.ClearanceHole:
                    return HoleFit.Fits(targetDiameterMm, nominalMm);
                case FitTargetKind.TappedHole:
                    return Math.Abs(nominalMm - targetDiameterMm) <= ThreadToleranceMm;
                case FitTargetKind.Shaft:
                    return nominalMm >= targetDiameterMm - ThreadToleranceMm
                        && nominalMm <= targetDiameterMm / MinimumShaftRatio;
                default:
                    return false;
            }
        }

        private static bool IsPositiveFinite(double value) =>
            value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
