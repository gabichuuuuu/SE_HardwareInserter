using System;
using System.Collections.Generic;
using System.Linq;

namespace SE_HardwareInserter.Core.Geometry
{
    /// <summary>Tipo y diámetro nominal de una pieza de la librería.</summary>
    public sealed class HardwareShape
    {
        /// <summary>Forma desconocida: se muestra solo con «Mostrar toda la librería».</summary>
        public static readonly HardwareShape Unknown = new HardwareShape(HardwareKind.Unknown, null);

        public HardwareShape(HardwareKind kind, double? nominalMm)
        {
            Kind = kind;
            NominalMm = nominalMm;
        }

        public HardwareKind Kind { get; }

        /// <summary>
        /// Diámetro nominal: el de la propiedad del archivo si existe; si no, el del vástago o del
        /// taladro medido. Null si no se conoce.
        /// </summary>
        public double? NominalMm { get; }
    }

    /// <summary>
    /// Deduce de las caras cilíndricas si una pieza es un tornillo (tiene vástago) o una tuerca o
    /// arandela (tiene un taladro que la atraviesa y nada más estrecho a su alrededor). No mira
    /// nombres de archivo ni carpetas.
    /// </summary>
    public static class HardwareShapeClassifier
    {
        private const double CoaxialDistanceToleranceMm = 0.05;
        private const double SpanToleranceMm = 0.05;
        private const double SizeToleranceMm = 0.05;
        private const double MinimumBoltRatio = 0.85;
        private const double MinimumBoreRatio = 0.8;
        private const double MaximumBoreRatio = 1.25;
        // Tramo de boca sin cilindro (chaflán, avellanado) que aún cuenta como taladro pasante.
        private const double MouthAllowanceRatio = 0.3;
        private static readonly double MinimumParallelDot = Math.Cos(Math.PI / 180.0);

        /// <summary>
        /// Clasifica la pieza. Con <paramref name="nominalMm"/> solo cuentan el vástago o el taladro
        /// de ese diámetro; sin él decide el eje más largo de la pieza.
        /// </summary>
        public static HardwareShape Classify(IReadOnlyList<CylinderFaceDescriptor> cylinders, double? nominalMm)
        {
            if (cylinders == null) throw new ArgumentNullException(nameof(cylinders));
            if (nominalMm.HasValue && !(nominalMm.Value > 0 && !double.IsInfinity(nominalMm.Value)))
            {
                nominalMm = null;
            }

            var clusters = BuildClusters(cylinders);
            if (clusters.Count == 0) return HardwareShape.Unknown;

            if (nominalMm.HasValue)
            {
                var nominal = nominalMm.Value;
                var isBolt = clusters.Any(cluster => cluster.ShaftDiameters.Any(shaft =>
                    shaft >= (nominal * MinimumBoltRatio) - SizeToleranceMm
                    && shaft <= nominal + SizeToleranceMm));
                var isRing = clusters.Any(cluster => cluster.ThroughBore is double bore
                    && bore >= (nominal * MinimumBoreRatio) - SizeToleranceMm
                    && bore <= (nominal * MaximumBoreRatio) + SizeToleranceMm);
                if (isBolt == isRing) return new HardwareShape(HardwareKind.Unknown, nominal);
                return new HardwareShape(isBolt ? HardwareKind.Bolt : HardwareKind.Ring, nominal);
            }

            // Sin nominal decide el eje que recorre más pieza; un empate entre tipos distintos no se
            // resuelve.
            var longest = clusters.Max(cluster => cluster.Span);
            var main = clusters.Where(cluster => cluster.Span >= longest - SpanToleranceMm).ToList();
            var shapes = main.Select(Describe).Where(shape => shape.Kind != HardwareKind.Unknown).ToList();
            if (shapes.Count == 0) return HardwareShape.Unknown;
            var kinds = shapes.Select(shape => shape.Kind).Distinct().ToList();
            if (kinds.Count != 1) return HardwareShape.Unknown;
            return shapes.OrderBy(shape => shape.NominalMm).First();
        }

        private static HardwareShape Describe(Cluster cluster)
        {
            if (cluster.ThroughBore is double bore) return new HardwareShape(HardwareKind.Ring, bore);
            if (cluster.MainShaft is double shaft) return new HardwareShape(HardwareKind.Bolt, shaft);
            return HardwareShape.Unknown;
        }

        private static List<Cluster> BuildClusters(IReadOnlyList<CylinderFaceDescriptor> cylinders)
        {
            var clusters = new List<Cluster>();
            foreach (var cylinder in cylinders)
            {
                if (cylinder == null || !cylinder.IsOuter.HasValue) continue;
                if (!(cylinder.RadiusMm > 0) || double.IsInfinity(cylinder.RadiusMm)) continue;
                if (!cylinder.Axis.IsFinite || cylinder.Axis.Length <= 1e-9) continue;
                if (!cylinder.AxisPoint.HasValue || !cylinder.AxisPoint.Value.IsFinite) continue;
                if (!cylinder.ExtentStartMm.HasValue || !cylinder.ExtentEndMm.HasValue) continue;

                var axis = cylinder.Axis.Normalize();
                var start = GeometryVector3.Along(cylinder.AxisPoint.Value, axis, cylinder.ExtentStartMm.Value);
                var end = GeometryVector3.Along(cylinder.AxisPoint.Value, axis, cylinder.ExtentEndMm.Value);
                if (!start.IsFinite || !end.IsFinite) continue;

                var cluster = clusters.FirstOrDefault(candidate => candidate.Contains(axis, start));
                if (cluster == null)
                {
                    cluster = new Cluster(axis, start);
                    clusters.Add(cluster);
                }
                cluster.Add(cylinder, start, end);
            }
            return clusters;
        }

        private sealed class Cluster
        {
            private readonly GeometryVector3 _axis;
            private readonly GeometryVector3 _origin;
            private readonly List<(bool Outer, double Diameter, double Minimum, double Maximum)> _faces =
                new List<(bool Outer, double Diameter, double Minimum, double Maximum)>();

            public Cluster(GeometryVector3 axis, GeometryVector3 origin)
            {
                _axis = axis;
                _origin = origin;
            }

            public double Span => _faces.Count == 0 ? 0 : _faces.Max(face => face.Maximum) - _faces.Min(face => face.Minimum);

            /// <summary>Diámetros efectivos de los cilindros exteriores.</summary>
            public IEnumerable<double> ShaftDiameters => _faces.Where(face => face.Outer).Select(face => face.Diameter);

            /// <summary>
            /// Diámetro del vástago sin nominal: el del cilindro exterior más largo (la punta reducida
            /// o el cuello bajo la cabeza son más cortos), o null.
            /// </summary>
            public double? MainShaft
            {
                get
                {
                    var shafts = _faces.Where(face => face.Outer).ToList();
                    if (shafts.Count == 0) return null;
                    var longest = shafts.Max(face => face.Maximum - face.Minimum);
                    return shafts.Where(face => face.Maximum - face.Minimum >= longest - SpanToleranceMm).Min(face => face.Diameter);
                }
            }

            /// <summary>
            /// Diámetro efectivo del taladro que recorre todo el eje sin un cilindro exterior más
            /// estrecho, o null. Un chaflán o avellanado en la boca deja sin cilindro un tramo corto
            /// de cada extremo; el hueco de una cabeza no atraviesa la pieza y no cuenta.
            /// </summary>
            public double? ThroughBore
            {
                get
                {
                    var bores = _faces.Where(face => !face.Outer).ToList();
                    if (bores.Count == 0) return null;
                    var bore = bores.Min(face => face.Diameter);
                    if (_faces.Any(face => face.Outer && face.Diameter <= bore + SizeToleranceMm)) return null;
                    var narrow = bores.Where(face => face.Diameter <= bore + SizeToleranceMm).ToList();
                    var minimum = _faces.Min(face => face.Minimum);
                    var maximum = _faces.Max(face => face.Maximum);
                    var allowance = Math.Max(0.5, bore * MouthAllowanceRatio);
                    var coversStart = narrow.Min(face => face.Minimum) <= minimum + allowance;
                    var coversEnd = narrow.Max(face => face.Maximum) >= maximum - allowance;
                    return coversStart && coversEnd ? bore : (double?)null;
                }
            }

            public bool Contains(GeometryVector3 axis, GeometryVector3 point)
            {
                if (Math.Abs(GeometryVector3.Dot(axis, _axis)) < MinimumParallelDot) return false;
                var offset = GeometryVector3.Subtract(point, _origin);
                var along = GeometryVector3.Dot(offset, _axis);
                var radial = GeometryVector3.Subtract(offset, new GeometryVector3(_axis.X * along, _axis.Y * along, _axis.Z * along));
                return radial.Length <= CoaxialDistanceToleranceMm;
            }

            public void Add(CylinderFaceDescriptor cylinder, GeometryVector3 start, GeometryVector3 end)
            {
                var first = GeometryVector3.Dot(GeometryVector3.Subtract(start, _origin), _axis);
                var second = GeometryVector3.Dot(GeometryVector3.Subtract(end, _origin), _axis);
                _faces.Add((cylinder.IsOuter == true, cylinder.EffectiveDiameterMm, Math.Min(first, second), Math.Max(first, second)));
            }
        }
    }
}
