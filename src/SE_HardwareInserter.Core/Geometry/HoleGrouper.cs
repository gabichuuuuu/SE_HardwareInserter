using System;
using System.Collections.Generic;
using System.Linq;

namespace SE_HardwareInserter.Core.Geometry
{
    /// <summary>Extremo de un agujero a lo largo de su eje.</summary>
    public enum HoleEnd
    {
        Minimum,
        Maximum,
    }

    /// <summary>
    /// Agujero deducido de las caras cilíndricas cóncavas de una pieza: el tramo de menor diámetro
    /// de una cadena coaxial, que es por donde pasa el vástago.
    /// </summary>
    public sealed class HoleCandidate
    {
        internal HoleCandidate(
            IReadOnlyList<int> faceSourceIndices,
            double diameterMm,
            GeometryVector3 axis,
            GeometryVector3 origin,
            double minimum,
            double maximum,
            bool widerAtMinimum,
            bool widerAtMaximum)
        {
            FaceSourceIndices = faceSourceIndices;
            DiameterMm = diameterMm;
            Axis = axis;
            Origin = origin;
            Minimum = minimum;
            Maximum = maximum;
            WiderAtMinimum = widerAtMinimum;
            WiderAtMaximum = widerAtMaximum;
        }

        /// <summary>Caras del tramo: una, o varias si Solid Edge partió la pared del agujero.</summary>
        public IReadOnlyList<int> FaceSourceIndices { get; }

        public double DiameterMm { get; }

        /// <summary>Eje unitario del agujero.</summary>
        public GeometryVector3 Axis { get; }

        /// <summary>Punto del eje desde el que se miden <see cref="Minimum"/> y <see cref="Maximum"/>.</summary>
        public GeometryVector3 Origin { get; }

        public double Minimum { get; }

        public double Maximum { get; }

        /// <summary>True si más allá del extremo mínimo continúa un tramo coaxial más ancho (refrentado).</summary>
        public bool WiderAtMinimum { get; }

        /// <summary>True si más allá del extremo máximo continúa un tramo coaxial más ancho (refrentado).</summary>
        public bool WiderAtMaximum { get; }
    }

    /// <summary>Agrupa caras cilíndricas cóncavas en agujeros.</summary>
    public static class HoleGrouper
    {
        private const double CoaxialDistanceToleranceMm = 0.01;
        private const double RadiusToleranceMm = 0.005;
        // Un chaflán entre el refrentado y el agujero separa sus caras cilíndricas.
        private const double ContiguityToleranceMm = 1.5;
        private static readonly double MinimumParallelDot = Math.Cos(Math.PI / 180.0);

        public static IReadOnlyList<HoleCandidate> Group(IReadOnlyList<CylinderFaceDescriptor> cylinders)
        {
            if (cylinders == null) throw new ArgumentNullException(nameof(cylinders));

            var clusters = new List<AxisCluster>();
            foreach (var cylinder in cylinders)
            {
                // Solo cuenta lo que se demuestra pared de agujero y con extensión conocida.
                if (cylinder == null || cylinder.IsOuter != false) continue;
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
                    cluster = new AxisCluster(axis, start);
                    clusters.Add(cluster);
                }
                cluster.Add(cylinder.SourceIndex, cylinder.RadiusMm, start, end);
            }

            var holes = new List<HoleCandidate>();
            foreach (var cluster in clusters)
            {
                foreach (var chain in SplitByContiguity(cluster.Segments))
                {
                    var targetRadius = chain.Min(segment => segment.RadiusMm);
                    var target = chain
                        .Where(segment => segment.RadiusMm <= targetRadius + RadiusToleranceMm)
                        .ToList();
                    var wider = chain
                        .Where(segment => segment.RadiusMm > targetRadius + RadiusToleranceMm)
                        .ToList();
                    foreach (var run in SplitByContiguity(target))
                    {
                        var minimum = run.Min(segment => segment.Minimum);
                        var maximum = run.Max(segment => segment.Maximum);
                        holes.Add(new HoleCandidate(
                            run.Select(segment => segment.SourceIndex).ToList(),
                            targetRadius * 2.0,
                            cluster.Axis,
                            cluster.Origin,
                            minimum,
                            maximum,
                            wider.Any(segment =>
                                segment.Minimum < minimum - RadiusToleranceMm &&
                                segment.Maximum >= minimum - ContiguityToleranceMm),
                            wider.Any(segment =>
                                segment.Maximum > maximum + RadiusToleranceMm &&
                                segment.Minimum <= maximum + ContiguityToleranceMm)));
                    }
                }
            }
            return holes;
        }

        private static List<List<Segment>> SplitByContiguity(IEnumerable<Segment> segments)
        {
            var chains = new List<List<Segment>>();
            List<Segment>? current = null;
            var reach = 0.0;
            foreach (var segment in segments.OrderBy(item => item.Minimum))
            {
                if (current == null || segment.Minimum > reach + ContiguityToleranceMm)
                {
                    current = new List<Segment>();
                    chains.Add(current);
                    reach = segment.Maximum;
                }
                current.Add(segment);
                reach = Math.Max(reach, segment.Maximum);
            }
            return chains;
        }

        private sealed class AxisCluster
        {
            public AxisCluster(GeometryVector3 axis, GeometryVector3 origin)
            {
                Axis = axis;
                Origin = origin;
            }

            public GeometryVector3 Axis { get; }

            public GeometryVector3 Origin { get; }

            public List<Segment> Segments { get; } = new List<Segment>();

            public bool Contains(GeometryVector3 axis, GeometryVector3 point)
            {
                if (Math.Abs(GeometryVector3.Dot(Axis, axis)) < MinimumParallelDot) return false;
                var delta = GeometryVector3.Subtract(point, Origin);
                var along = GeometryVector3.Dot(delta, Axis);
                return GeometryVector3.Along(delta, Axis, -along).Length <= CoaxialDistanceToleranceMm;
            }

            public void Add(int sourceIndex, double radiusMm, GeometryVector3 start, GeometryVector3 end)
            {
                var first = GeometryVector3.Dot(GeometryVector3.Subtract(start, Origin), Axis);
                var second = GeometryVector3.Dot(GeometryVector3.Subtract(end, Origin), Axis);
                Segments.Add(new Segment(sourceIndex, radiusMm, Math.Min(first, second), Math.Max(first, second)));
            }
        }

        private sealed class Segment
        {
            public Segment(int sourceIndex, double radiusMm, double minimum, double maximum)
            {
                SourceIndex = sourceIndex;
                RadiusMm = radiusMm;
                Minimum = minimum;
                Maximum = maximum;
            }

            public int SourceIndex { get; }

            public double RadiusMm { get; }

            public double Minimum { get; }

            public double Maximum { get; }
        }
    }

    /// <summary>Decide por qué extremo de un agujero entra el tornillo.</summary>
    public static class HoleSideSelector
    {
        /// <summary>
        /// Devuelve el extremo con cara de apoyo donde asienta la cabeza, o null si ninguno la tiene.
        /// Con apoyo en los dos, un refrentado decide; si no, el lado que mira al observador.
        /// <paramref name="flip"/> solo cambia el lado cuando los dos extremos son posibles, y
        /// <paramref name="axisTowardsViewer"/> es el producto escalar del eje del agujero (en el
        /// ensamblaje) con la dirección hacia el observador.
        /// </summary>
        public static HoleEnd? Choose(
            bool supportAtMinimum,
            bool supportAtMaximum,
            bool widerAtMinimum,
            bool widerAtMaximum,
            double axisTowardsViewer,
            bool flip)
        {
            if (!supportAtMinimum && !supportAtMaximum) return null;
            if (!supportAtMaximum) return HoleEnd.Minimum;
            if (!supportAtMinimum) return HoleEnd.Maximum;

            HoleEnd preferred;
            if (widerAtMinimum != widerAtMaximum)
            {
                preferred = widerAtMinimum ? HoleEnd.Minimum : HoleEnd.Maximum;
            }
            else
            {
                preferred = axisTowardsViewer >= 0 ? HoleEnd.Maximum : HoleEnd.Minimum;
            }

            if (!flip) return preferred;
            return preferred == HoleEnd.Minimum ? HoleEnd.Maximum : HoleEnd.Minimum;
        }
    }
}
