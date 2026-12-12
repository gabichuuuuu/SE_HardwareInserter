using System;
using System.Collections.Generic;
using SE_HardwareInserter.Core.Localization;

namespace SE_HardwareInserter.Core.Geometry
{
    /// <summary>Vector o punto tridimensional administrado, independiente de COM.</summary>
    public readonly struct GeometryVector3
    {
        public GeometryVector3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }

        public double Y { get; }

        public double Z { get; }

        /// <summary>True si las tres componentes son números finitos.</summary>
        public bool IsFinite =>
            IsFiniteValue(X) && IsFiniteValue(Y) && IsFiniteValue(Z);

        /// <summary>Módulo del vector.</summary>
        public double Length => Math.Sqrt((X * X) + (Y * Y) + (Z * Z));

        /// <summary>Vector unitario con la misma dirección; el módulo debe ser distinto de cero.</summary>
        public GeometryVector3 Normalize()
        {
            var length = Length;
            return new GeometryVector3(X / length, Y / length, Z / length);
        }

        /// <summary>Producto escalar.</summary>
        public static double Dot(GeometryVector3 first, GeometryVector3 second) =>
            (first.X * second.X) + (first.Y * second.Y) + (first.Z * second.Z);

        /// <summary>Diferencia <paramref name="first"/> − <paramref name="second"/>.</summary>
        public static GeometryVector3 Subtract(GeometryVector3 first, GeometryVector3 second) =>
            new GeometryVector3(first.X - second.X, first.Y - second.Y, first.Z - second.Z);

        /// <summary>Punto <paramref name="origin"/> desplazado <paramref name="distance"/> según <paramref name="direction"/>.</summary>
        public static GeometryVector3 Along(GeometryVector3 origin, GeometryVector3 direction, double distance) =>
            new GeometryVector3(
                origin.X + (direction.X * distance),
                origin.Y + (direction.Y * distance),
                origin.Z + (direction.Z * distance));

        private static bool IsFiniteValue(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value);
    }

    /// <summary>
    /// Cara cilíndrica descrita sin COM. La extensión axial son las posiciones de sus dos extremos
    /// medidas a lo largo de <see cref="Axis"/> desde <see cref="AxisPoint"/>, que es un punto
    /// cualquiera del eje: Solid Edge no sitúa el punto base del cilindro en un extremo de la cara.
    /// </summary>
    public sealed class CylinderFaceDescriptor
    {
        public CylinderFaceDescriptor(
            int sourceIndex,
            double radiusMm,
            GeometryVector3 axis,
            GeometryVector3? axisPoint,
            double? extentStartMm,
            double? extentEndMm,
            bool? isOuter,
            double? threadDiameterMm = null)
        {
            SourceIndex = sourceIndex;
            RadiusMm = radiusMm;
            Axis = axis;
            AxisPoint = axisPoint;
            ExtentStartMm = extentStartMm;
            ExtentEndMm = extentEndMm;
            IsOuter = isOuter;
            ThreadDiameterMm = threadDiameterMm;
        }

        public int SourceIndex { get; }

        public double RadiusMm { get; }

        public GeometryVector3 Axis { get; }

        public GeometryVector3? AxisPoint { get; }

        public double? ExtentStartMm { get; }

        public double? ExtentEndMm { get; }

        /// <summary>
        /// True si el material queda dentro del cilindro (vástago), false si es la pared de un
        /// agujero y null si no pudo determinarse.
        /// </summary>
        public bool? IsOuter { get; }

        /// <summary>
        /// Diámetro nominal de la rosca de la cara (la del taladro o la del vástago), o null si no
        /// tiene. La pared de un agujero roscado está a la broca, no al nominal.
        /// </summary>
        public double? ThreadDiameterMm { get; }

        /// <summary>Diámetro que cuenta para el encaje: el de la rosca si la hay, si no el geométrico.</summary>
        public double EffectiveDiameterMm => ThreadDiameterMm ?? RadiusMm * 2.0;
    }

    /// <summary>Cara plana descrita sin COM, con su normal exterior al material.</summary>
    public sealed class PlaneFaceDescriptor
    {
        public PlaneFaceDescriptor(
            int sourceIndex,
            GeometryVector3 outwardNormal,
            GeometryVector3? point,
            int? loopCount)
        {
            SourceIndex = sourceIndex;
            OutwardNormal = outwardNormal;
            Point = point;
            LoopCount = loopCount;
        }

        public int SourceIndex { get; }

        public GeometryVector3 OutwardNormal { get; }

        /// <summary>Un punto del plano, o null si no pudo leerse.</summary>
        public GeometryVector3? Point { get; }

        /// <summary>Número de contornos de la cara; un asiento rodea el vástago y tiene al menos dos.</summary>
        public int? LoopCount { get; }
    }

    /// <summary>Estado de la clasificación geométrica automática.</summary>
    public enum FastenerGeometryStatus
    {
        Unsupported,
        Ambiguous,
        Resolved,
    }

    /// <summary>Pareja vástago/asiento elegida, o el motivo por el que no se eligió ninguna.</summary>
    public sealed class FastenerGeometryClassification
    {
        internal FastenerGeometryClassification(
            FastenerGeometryStatus status,
            int cylinderSourceIndex,
            int planeSourceIndex,
            double shankDiameterMm,
            string message)
        {
            Status = status;
            CylinderSourceIndex = cylinderSourceIndex;
            PlaneSourceIndex = planeSourceIndex;
            ShankDiameterMm = shankDiameterMm;
            Message = message;
        }

        public FastenerGeometryStatus Status { get; }

        public int CylinderSourceIndex { get; }

        public int PlaneSourceIndex { get; }

        /// <summary>Diámetro del vástago elegido; cero si no se resolvió.</summary>
        public double ShankDiameterMm { get; }

        public string Message { get; }
    }

    /// <summary>
    /// Identifica el vástago y el asiento bajo cabeza de un tornillo a partir de sus caras.
    /// El vástago puede estar partido en varias caras coaxiales (rosca, moleteado); el asiento es
    /// la cara plana anular situada en un extremo del vástago y orientada hacia él. Sin una pareja
    /// inequívoca no se elige ninguna cara.
    /// </summary>
    public sealed class FastenerGeometryClassifier
    {
        private const double MinimumDominanceRatio = 1.25;
        private const double CoaxialDistanceToleranceMm = 0.01;
        private const double RadiusToleranceMm = 0.005;
        private const double MaximumParallelAngleRadians = Math.PI / 180.0;
        private static readonly double MinimumParallelDot = Math.Cos(MaximumParallelAngleRadians);

        public FastenerGeometryClassification Classify(
            double holeDiameterMm,
            IReadOnlyList<CylinderFaceDescriptor> cylinders,
            IReadOnlyList<PlaneFaceDescriptor> planes)
        {
            if (!IsPositiveFinite(holeDiameterMm))
            {
                throw new ArgumentOutOfRangeException(nameof(holeDiameterMm));
            }
            if (cylinders == null) throw new ArgumentNullException(nameof(cylinders));
            if (planes == null) throw new ArgumentNullException(nameof(planes));

            var hasUnverified = false;
            var groups = new List<ShankGroup>();
            foreach (var cylinder in cylinders)
            {
                if (!IsShankCandidate(cylinder, holeDiameterMm)) continue;

                var axis = cylinder.Axis.Normalize();
                if (!cylinder.AxisPoint.HasValue || !cylinder.AxisPoint.Value.IsFinite ||
                    !cylinder.ExtentStartMm.HasValue || !cylinder.ExtentEndMm.HasValue ||
                    !IsFinite(cylinder.ExtentStartMm.Value) || !IsFinite(cylinder.ExtentEndMm.Value))
                {
                    // Sin extensión no puede demostrarse qué plano queda en su extremo.
                    if (HasParallelPlane(axis, planes)) hasUnverified = true;
                    continue;
                }

                var start = GeometryVector3.Along(cylinder.AxisPoint.Value, axis, cylinder.ExtentStartMm.Value);
                var end = GeometryVector3.Along(cylinder.AxisPoint.Value, axis, cylinder.ExtentEndMm.Value);
                var group = FindGroup(groups, cylinder.RadiusMm, axis, start);
                if (group == null)
                {
                    group = new ShankGroup(cylinder.RadiusMm, axis, start);
                    groups.Add(group);
                }
                group.Add(cylinder.SourceIndex, start, end);
            }

            var resolved = new List<GroupCandidate>();
            var hasTwoEndedGroup = false;
            foreach (var group in groups)
            {
                var candidate = FindSeat(group, planes, holeDiameterMm, ref hasUnverified, out var twoEnded);
                if (twoEnded) hasTwoEndedGroup = true;
                if (candidate != null) resolved.Add(candidate);
            }

            if (resolved.Count == 0)
            {
                if (hasTwoEndedGroup)
                {
                    return Unresolved(
                        FastenerGeometryStatus.Ambiguous,
                        L10n.T(
                            "The shank has support faces at both ends; use guided selection.",
                            "El vástago tiene caras de apoyo en sus dos extremos; use selección guiada.",
                            "De schacht heeft steunvlakken aan beide uiteinden; gebruik begeleide selectie.",
                            "Batang mempunyai muka sokongan di kedua-dua hujung; gunakan pemilihan berpandu."));
                }
                if (hasUnverified)
                {
                    return Unresolved(
                        FastenerGeometryStatus.Ambiguous,
                        L10n.T(
                            "There are compatible candidates, but data is missing to prove which plane is the seat.",
                            "Hay candidatos compatibles, pero faltan datos para demostrar qué plano es el asiento.",
                            "Er zijn passende kandidaten, maar er ontbreken gegevens om aan te tonen welk vlak het zitvlak is.",
                            "Terdapat calon yang serasi, tetapi data tidak mencukupi untuk membuktikan satah mana yang menjadi dudukan."));
                }
                return Unresolved(
                    FastenerGeometryStatus.Unsupported,
                    L10n.T(
                        "There is no shank matching the hole diameter with a seat face at its end.",
                        "No hay un vástago compatible con el diámetro del agujero y una cara de asiento en su extremo.",
                        "Er is geen schacht die bij de gatdiameter past met een zitvlak aan het uiteinde.",
                        "Tiada batang yang sepadan dengan diameter lubang dan mempunyai muka dudukan di hujungnya."));
            }

            if (hasUnverified || hasTwoEndedGroup)
            {
                return Unresolved(
                    FastenerGeometryStatus.Ambiguous,
                    L10n.T(
                        "There is a valid pair and other candidates that cannot be ruled out; use guided selection.",
                        "Hay una pareja válida y otros candidatos que no pueden descartarse; use selección guiada.",
                        "Er is een geldig paar en er zijn andere kandidaten die niet kunnen worden uitgesloten; gebruik begeleide selectie.",
                        "Terdapat pasangan yang sah dan calon lain yang tidak dapat diketepikan; gunakan pemilihan berpandu."));
            }

            resolved.Sort((first, second) => second.Score.CompareTo(first.Score));
            var best = resolved[0];
            if (resolved.Count > 1 && best.Score < resolved[1].Score * MinimumDominanceRatio)
            {
                return Unresolved(
                    FastenerGeometryStatus.Ambiguous,
                    L10n.T(
                        "There are several compatible shanks and none is clearly dominant; use guided selection.",
                        "Hay varios vástagos compatibles sin uno dominante inequívoco; use selección guiada.",
                        "Er zijn meerdere passende schachten en geen enkele is duidelijk dominant; gebruik begeleide selectie.",
                        "Terdapat beberapa batang yang serasi dan tiada satu pun yang jelas dominan; gunakan pemilihan berpandu."));
            }

            return new FastenerGeometryClassification(
                FastenerGeometryStatus.Resolved,
                best.CylinderSourceIndex,
                best.PlaneSourceIndex,
                best.DiameterMm,
                L10n.T(
                    "The shank and the seat form a dominant compatible pair.",
                    "El vástago y el asiento forman una pareja compatible dominante.",
                    "De schacht en het zitvlak vormen een dominant passend paar.",
                    "Batang dan dudukan membentuk pasangan serasi yang dominan."));
        }

        private static FastenerGeometryClassification Unresolved(FastenerGeometryStatus status, string message) =>
            new FastenerGeometryClassification(status, -1, -1, 0, message);

        private static bool IsShankCandidate(CylinderFaceDescriptor cylinder, double holeDiameterMm)
        {
            if (cylinder == null ||
                cylinder.IsOuter == false ||
                !IsPositiveFinite(cylinder.RadiusMm) ||
                !cylinder.Axis.IsFinite ||
                cylinder.Axis.Length <= 1e-9)
            {
                return false;
            }
            return HoleFit.Fits(holeDiameterMm, cylinder.EffectiveDiameterMm);
        }

        private static bool HasParallelPlane(GeometryVector3 axis, IReadOnlyList<PlaneFaceDescriptor> planes)
        {
            foreach (var plane in planes)
            {
                if (IsParallel(axis, plane)) return true;
            }
            return false;
        }

        private static bool IsParallel(GeometryVector3 axis, PlaneFaceDescriptor plane)
        {
            if (plane == null || !plane.OutwardNormal.IsFinite || plane.OutwardNormal.Length <= 1e-9)
            {
                return false;
            }
            var dot = Math.Abs(GeometryVector3.Dot(axis, plane.OutwardNormal.Normalize()));
            return dot >= MinimumParallelDot;
        }

        private static ShankGroup? FindGroup(
            List<ShankGroup> groups,
            double radiusMm,
            GeometryVector3 axis,
            GeometryVector3 pointOnAxis)
        {
            foreach (var group in groups)
            {
                if (Math.Abs(group.RadiusMm - radiusMm) > RadiusToleranceMm) continue;
                if (Math.Abs(GeometryVector3.Dot(group.Axis, axis)) < MinimumParallelDot) continue;

                var delta = GeometryVector3.Subtract(pointOnAxis, group.Origin);
                var along = GeometryVector3.Dot(delta, group.Axis);
                var radial = GeometryVector3.Along(delta, group.Axis, -along);
                if (radial.Length <= CoaxialDistanceToleranceMm) return group;
            }
            return null;
        }

        private static GroupCandidate? FindSeat(
            ShankGroup group,
            IReadOnlyList<PlaneFaceDescriptor> planes,
            double holeDiameterMm,
            ref bool hasUnverified,
            out bool twoEnded)
        {
            twoEnded = false;
            var diameterMm = group.RadiusMm * 2.0;
            var middle = (group.Minimum + group.Maximum) / 2.0;
            // Radio de acuerdo bajo cabeza y cara de arandela: el asiento queda cerca del extremo.
            var tolerance = Math.Max(0.5, diameterMm * 0.15);

            PlaneFaceDescriptor? atMinimum = null;
            PlaneFaceDescriptor? atMaximum = null;
            var positionAtMinimum = 0.0;
            var positionAtMaximum = 0.0;
            foreach (var plane in planes)
            {
                if (!IsParallel(group.Axis, plane)) continue;
                if (!plane.Point.HasValue || !plane.Point.Value.IsFinite)
                {
                    hasUnverified = true;
                    continue;
                }

                var position = GeometryVector3.Dot(
                    GeometryVector3.Subtract(plane.Point.Value, group.Origin),
                    group.Axis);
                var nearMinimum = Math.Abs(position - group.Minimum) <= Math.Abs(position - group.Maximum);
                var distance = Math.Abs(position - (nearMinimum ? group.Minimum : group.Maximum));
                if (distance > tolerance) continue;

                // El asiento mira hacia el vástago; la punta y la cara superior de la cabeza, hacia fuera.
                var towardsShank = middle - position;
                var facing = GeometryVector3.Dot(plane.OutwardNormal.Normalize(), group.Axis) * towardsShank;
                if (facing <= 0) continue;

                if (plane.LoopCount.HasValue && plane.LoopCount.Value < 2) continue;
                if (!plane.LoopCount.HasValue)
                {
                    hasUnverified = true;
                    continue;
                }

                // Entre varias caras del mismo extremo apoya la que más sobresale hacia el vástago.
                if (nearMinimum)
                {
                    if (atMinimum == null || position > positionAtMinimum)
                    {
                        atMinimum = plane;
                        positionAtMinimum = position;
                    }
                }
                else if (atMaximum == null || position < positionAtMaximum)
                {
                    atMaximum = plane;
                    positionAtMaximum = position;
                }
            }

            if (atMinimum != null && atMaximum != null)
            {
                twoEnded = true;
                return null;
            }

            var seat = atMinimum ?? atMaximum;
            if (seat == null) return null;

            var seatDistance = atMinimum != null
                ? Math.Abs(positionAtMinimum - group.Minimum)
                : Math.Abs(positionAtMaximum - group.Maximum);
            var diameterError = Math.Abs(holeDiameterMm - diameterMm);
            var diameterScore = 1.0 - Math.Min(1.0, diameterError / holeDiameterMm);
            var slenderness = (group.Maximum - group.Minimum) / Math.Max(diameterMm, 0.001);
            var lengthScore = slenderness / (1.0 + slenderness);
            var proximityScore = 1.0 - (seatDistance / tolerance);
            var score = (4.0 * diameterScore) + (2.0 * lengthScore) + (3.0 * proximityScore);
            return new GroupCandidate(group.LongestMemberIndex, seat.SourceIndex, diameterMm, score);
        }

        private static bool IsFinite(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value);

        private static bool IsPositiveFinite(double value) => value > 0 && IsFinite(value);

        /// <summary>Caras coaxiales del mismo radio tratadas como un único vástago.</summary>
        private sealed class ShankGroup
        {
            private double _longestLength = -1;

            public ShankGroup(double radiusMm, GeometryVector3 axis, GeometryVector3 origin)
            {
                RadiusMm = radiusMm;
                Axis = axis;
                Origin = origin;
                Minimum = double.MaxValue;
                Maximum = double.MinValue;
            }

            public double RadiusMm { get; }

            public GeometryVector3 Axis { get; }

            public GeometryVector3 Origin { get; }

            public double Minimum { get; private set; }

            public double Maximum { get; private set; }

            public int LongestMemberIndex { get; private set; }

            public void Add(int sourceIndex, GeometryVector3 start, GeometryVector3 end)
            {
                var first = GeometryVector3.Dot(GeometryVector3.Subtract(start, Origin), Axis);
                var second = GeometryVector3.Dot(GeometryVector3.Subtract(end, Origin), Axis);
                Minimum = Math.Min(Minimum, Math.Min(first, second));
                Maximum = Math.Max(Maximum, Math.Max(first, second));
                var length = Math.Abs(second - first);
                if (length > _longestLength)
                {
                    _longestLength = length;
                    LongestMemberIndex = sourceIndex;
                }
            }
        }

        private sealed class GroupCandidate
        {
            public GroupCandidate(int cylinderSourceIndex, int planeSourceIndex, double diameterMm, double score)
            {
                CylinderSourceIndex = cylinderSourceIndex;
                PlaneSourceIndex = planeSourceIndex;
                DiameterMm = diameterMm;
                Score = score;
            }

            public int CylinderSourceIndex { get; }

            public int PlaneSourceIndex { get; }

            public double DiameterMm { get; }

            public double Score { get; }
        }
    }
}
