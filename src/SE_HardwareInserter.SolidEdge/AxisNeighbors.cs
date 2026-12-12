using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeAssembly;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Vástago seleccionado en el ensamblaje (un tornillo, un espárrago, una rosca exterior): recibe
    /// tuercas y arandelas. El asiento se busca al colocar, porque cada arandela lo desplaza.
    /// </summary>
    public sealed class DetectedShaft : IDisposable
    {
        private Occurrence? _occurrence;
        private Face? _face;

        internal DetectedShaft(
            Occurrence occurrence,
            Face face,
            string assemblyFullName,
            string occurrenceName,
            int faceId,
            double diameterMm,
            bool threaded)
        {
            _occurrence = occurrence ?? throw new ArgumentNullException(nameof(occurrence));
            _face = face ?? throw new ArgumentNullException(nameof(face));
            AssemblyFullName = assemblyFullName;
            OccurrenceName = occurrenceName;
            Key = DetectedHole.CreateKey(occurrenceName, faceId);
            DiameterMm = diameterMm;
            IsThreaded = threaded;
        }

        public string Key { get; }

        public string AssemblyFullName { get; }

        public string OccurrenceName { get; }

        /// <summary>Diámetro del vástago: el nominal de su rosca si la tiene, si no el geométrico.</summary>
        public double DiameterMm { get; }

        public bool IsThreaded { get; }

        internal Occurrence Occurrence => _occurrence ?? throw new ObjectDisposedException(nameof(DetectedShaft));

        internal Face Face => _face ?? throw new ObjectDisposedException(nameof(DetectedShaft));

        public void Dispose()
        {
            ComInterop.ReleaseOwned(ref _face);
            ComInterop.ReleaseOwned(ref _occurrence);
        }
    }

    /// <summary>Lo detectado con un clic: agujeros, o un vástago, y cuántos agujeros ya tenían hardware.</summary>
    public sealed class DetectionResult
    {
        public DetectionResult(IReadOnlyList<DetectedHole> holes, DetectedShaft? shaft, int occupiedCount)
        {
            Holes = holes ?? throw new ArgumentNullException(nameof(holes));
            Shaft = shaft;
            OccupiedCount = occupiedCount;
        }

        public IReadOnlyList<DetectedHole> Holes { get; }

        public DetectedShaft? Shaft { get; }

        public int OccupiedCount { get; }
    }

    /// <summary>Cara donde apoyar una tuerca o arandela en un vástago. Posee sus objetos COM.</summary>
    internal sealed class ShaftSeat : IDisposable
    {
        private Face? _face;
        private Occurrence? _occurrence;

        public ShaftSeat(Face face, Occurrence occurrence, GeometryVector3 outwardNormal)
        {
            _face = face;
            _occurrence = occurrence;
            OutwardNormal = outwardNormal;
        }

        public Face Face => _face ?? throw new ObjectDisposedException(nameof(ShaftSeat));

        public Occurrence Occurrence => _occurrence ?? throw new ObjectDisposedException(nameof(ShaftSeat));

        /// <summary>Normal exterior de la cara en el ensamblaje: apunta hacia donde va la tuerca.</summary>
        public GeometryVector3 OutwardNormal { get; }

        public void Dispose()
        {
            ComInterop.ReleaseOwned(ref _face);
            ComInterop.ReleaseOwned(ref _occurrence);
        }
    }

    /// <summary>
    /// Agujeros coaxiales de las piezas vecinas de un ensamblaje. Sirve para tratar como un solo
    /// agujero los de piezas apiladas y para encontrar dónde apoya una tuerca en un vástago. Solo
    /// mira piezas colocadas directamente en el ensamblaje, preseleccionadas por su caja envolvente.
    /// </summary>
    internal sealed class AxisNeighbors : IDisposable
    {
        private const double MetresToMillimetres = 1000.0;
        private const double BoxMarginMm = 0.5;
        private const double CoaxialToleranceMm = 0.05;
        private const double ContactToleranceMm = 0.1;
        private const double MinimumProtrusionMm = 0.5;
        private const int MaximumStackLength = 20;
        private static readonly double MinimumParallelDot = Math.Cos(Math.PI / 180.0);

        private readonly AssemblyDocument _assembly;
        private readonly string _assemblyFullName;
        private List<Neighbour>? _neighbours;

        public AxisNeighbors(AssemblyDocument assembly, string assemblyFullName)
        {
            _assembly = assembly;
            _assemblyFullName = assemblyFullName;
        }

        /// <summary>
        /// Une cada agujero con los coaxiales de las piezas que lo tocan: un extremo tapado por otra
        /// pieza toma el apoyo libre del final de la pila, o se queda sin apoyo si la pila acaba
        /// cerrada. Devuelve los agujeros sin repetir la misma pila.
        /// </summary>
        public List<DetectedHole> JoinStacks(List<DetectedHole> holes)
        {
            foreach (var hole in holes)
            {
                foreach (var end in new[] { HoleEnd.Minimum, HoleEnd.Maximum })
                {
                    if (hole.GetSupportFace(end) == null) continue;
                    ExtendStack(hole, end);
                }
            }

            var result = new List<DetectedHole>();
            foreach (var hole in holes)
            {
                if (result.Any(kept => kept.StackKeys.HasKey(hole.Key)))
                {
                    hole.Dispose();
                    continue;
                }
                result.Add(hole);
            }
            return result;
        }

        /// <summary>
        /// Caras libres, al final de las pilas que atraviesa el vástago, donde puede apoyar una tuerca:
        /// el vástago debe sobresalir de ellas y no estar tapadas por la propia pieza del vástago (la
        /// cabeza del tornillo).
        /// </summary>
        public List<ShaftSeat> FindSeats(DetectedShaft shaft)
        {
            var seats = new List<ShaftSeat>();
            if (!ShaftGeometry.TryRead(shaft, out var geometry)) return seats;

            var holes = new List<(DetectedHole Hole, double Low, double High, HoleEnd LowEnd)>();
            foreach (var neighbour in NeighboursAlong(geometry.Start, geometry.End, shaft.OccurrenceName))
            {
                foreach (var hole in neighbour.Holes)
                {
                    if (!IsCoaxial(hole, geometry.Start, geometry.Axis)) continue;
                    var minimum = Position(hole.MinimumPointInAssembly, geometry);
                    var maximum = Position(hole.MaximumPointInAssembly, geometry);
                    var low = Math.Min(minimum, maximum);
                    var high = Math.Max(minimum, maximum);
                    if (high < geometry.Low - ContactToleranceMm || low > geometry.High + ContactToleranceMm) continue;
                    holes.Add((hole, low, high, minimum <= maximum ? HoleEnd.Minimum : HoleEnd.Maximum));
                }
            }
            holes.Sort((first, second) => first.Low.CompareTo(second.Low));

            // Tramos de agujeros contiguos: sus dos extremos son los candidatos.
            var index = 0;
            while (index < holes.Count)
            {
                var first = holes[index];
                var last = first;
                while (index + 1 < holes.Count && holes[index + 1].Low <= last.High + ContactToleranceMm)
                {
                    index++;
                    if (holes[index].High > last.High) last = holes[index];
                }
                index++;

                var lowEnd = first.LowEnd;
                var highEnd = last.LowEnd == HoleEnd.Minimum ? HoleEnd.Maximum : HoleEnd.Minimum;
                var downward = new GeometryVector3(-geometry.Axis.X, -geometry.Axis.Y, -geometry.Axis.Z);
                TryAddSeat(seats, first.Hole, lowEnd, first.Low, downward, geometry, protrudes: geometry.Low < first.Low - MinimumProtrusionMm);
                TryAddSeat(seats, last.Hole, highEnd, last.High, geometry.Axis, geometry, protrudes: geometry.High > last.High + MinimumProtrusionMm);
            }
            return seats;
        }

        public void Dispose()
        {
            if (_neighbours == null) return;
            foreach (var neighbour in _neighbours) neighbour.Dispose();
            _neighbours = null;
        }

        private static void TryAddSeat(
            List<ShaftSeat> seats,
            DetectedHole hole,
            HoleEnd end,
            double position,
            GeometryVector3 outward,
            ShaftGeometry geometry,
            bool protrudes)
        {
            if (!protrudes) return;
            var face = hole.GetSupportFace(end);
            if (face == null) return;
            // Tapada por la propia pieza del vástago: es la cabeza del tornillo.
            if (geometry.HasOpposingPlaneAt(position, outward)) return;
            seats.Add(new ShaftSeat(ComInterop.Duplicate(face), ComInterop.Duplicate(hole.GetSupportOccurrence(end)), outward));
        }

        private void ExtendStack(DetectedHole hole, HoleEnd end)
        {
            var point = hole.GetEndPoint(end);
            var outward = hole.GetSupportOutwardNormal(end);
            var visited = new HashSet<string>(StringComparer.Ordinal) { hole.OccurrenceName };
            var covered = false;
            Face? farFace = null;
            Occurrence? farOccurrence = null;

            for (var step = 0; step < MaximumStackLength; step++)
            {
                var touching = FindTouching(point, outward, hole.AxisInAssembly, visited);
                if (touching == null) break;
                var (next, nearEnd) = touching.Value;
                covered = true;
                visited.Add(next.OccurrenceName);
                foreach (var key in next.StackKeys) hole.AddStackKey(key);

                var farEnd = nearEnd == HoleEnd.Minimum ? HoleEnd.Maximum : HoleEnd.Minimum;
                farFace = next.GetSupportFace(farEnd);
                farOccurrence = next.GetSupportOccurrence(farEnd);
                if (farFace == null) break;
                point = next.GetEndPoint(farEnd);
            }

            if (!covered) return;
            hole.ReplaceSupport(
                end,
                farFace == null ? null : ComInterop.Duplicate(farFace),
                farFace == null || farOccurrence == null ? null : ComInterop.Duplicate(farOccurrence));
        }

        private (DetectedHole Hole, HoleEnd End)? FindTouching(
            GeometryVector3 point,
            GeometryVector3 outward,
            GeometryVector3 axis,
            ISet<string> excluded)
        {
            foreach (var neighbour in NeighboursAlong(point, point, excludedName: null))
            {
                if (excluded.Contains(neighbour.Name)) continue;
                foreach (var hole in neighbour.Holes)
                {
                    if (Math.Abs(GeometryVector3.Dot(hole.AxisInAssembly, axis)) < MinimumParallelDot) continue;
                    if (!IsCoaxial(hole, point, axis)) continue;
                    foreach (var end in new[] { HoleEnd.Minimum, HoleEnd.Maximum })
                    {
                        if (hole.GetSupportFace(end) == null) continue;
                        if (GeometryVector3.Subtract(hole.GetEndPoint(end), point).Length > ContactToleranceMm) continue;
                        // La cara que toca mira en sentido contrario a la nuestra.
                        if (GeometryVector3.Dot(hole.GetSupportOutwardNormal(end), outward) > -MinimumParallelDot) continue;
                        return (hole, end);
                    }
                }
            }
            return null;
        }

        private static bool IsCoaxial(DetectedHole hole, GeometryVector3 point, GeometryVector3 axis)
        {
            if (Math.Abs(GeometryVector3.Dot(hole.AxisInAssembly, axis)) < MinimumParallelDot) return false;
            var offset = GeometryVector3.Subtract(point, hole.MinimumPointInAssembly);
            var along = GeometryVector3.Dot(offset, hole.AxisInAssembly);
            var radial = GeometryVector3.Along(offset, hole.AxisInAssembly, -along);
            return radial.Length <= CoaxialToleranceMm;
        }

        private static double Position(GeometryVector3 point, ShaftGeometry geometry) =>
            GeometryVector3.Dot(GeometryVector3.Subtract(point, geometry.Start), geometry.Axis);

        /// <summary>Piezas, salvo la indicada, cuya caja envolvente toca el segmento.</summary>
        private IEnumerable<Neighbour> NeighboursAlong(GeometryVector3 from, GeometryVector3 to, string? excludedName)
        {
            foreach (var neighbour in LoadNeighbours())
            {
                if (excludedName != null && neighbour.Name == excludedName) continue;
                if (!neighbour.Touches(from, to)) continue;
                neighbour.EnsureScanned(_assemblyFullName);
                yield return neighbour;
            }
        }

        private List<Neighbour> LoadNeighbours()
        {
            if (_neighbours != null) return _neighbours;
            _neighbours = new List<Neighbour>();
            Occurrences? occurrences = null;
            try
            {
                occurrences = _assembly.Occurrences;
                for (var index = 1; index <= occurrences.Count; index++)
                {
                    Occurrence? occurrence = null;
                    try
                    {
                        occurrence = occurrences.Item(index);
                        if (occurrence.Subassembly) continue;
                        Array minimum = new double[3];
                        Array maximum = new double[3];
                        occurrence.GetRangeBox(ref minimum, ref maximum);
                        if (!FaceGeometryReader.TryReadVector(minimum, MetresToMillimetres, out var low) ||
                            !FaceGeometryReader.TryReadVector(maximum, MetresToMillimetres, out var high))
                        {
                            continue;
                        }
                        _neighbours.Add(new Neighbour(occurrence, occurrence.Name, low, high));
                        occurrence = null;
                    }
                    catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
                    {
                        // Una pieza ilegible no puede formar parte de la pila.
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref occurrence);
                    }
                }
            }
            finally
            {
                ComInterop.ReleaseOwned(ref occurrences);
            }
            return _neighbours;
        }

        private sealed class Neighbour : IDisposable
        {
            private Occurrence? _occurrence;
            private readonly GeometryVector3 _low;
            private readonly GeometryVector3 _high;
            private List<DetectedHole>? _holes;

            public Neighbour(Occurrence occurrence, string name, GeometryVector3 low, GeometryVector3 high)
            {
                _occurrence = occurrence;
                Name = name;
                _low = new GeometryVector3(Math.Min(low.X, high.X), Math.Min(low.Y, high.Y), Math.Min(low.Z, high.Z));
                _high = new GeometryVector3(Math.Max(low.X, high.X), Math.Max(low.Y, high.Y), Math.Max(low.Z, high.Z));
            }

            public string Name { get; }

            public IReadOnlyList<DetectedHole> Holes => (IReadOnlyList<DetectedHole>?)_holes ?? Array.Empty<DetectedHole>();

            /// <summary>True si la caja, ampliada un margen, corta el segmento.</summary>
            public bool Touches(GeometryVector3 from, GeometryVector3 to)
            {
                // Recorte del segmento contra la caja (método de las franjas).
                double start = 0, finish = 1;
                var origin = new[] { from.X, from.Y, from.Z };
                var delta = new[] { to.X - from.X, to.Y - from.Y, to.Z - from.Z };
                var low = new[] { _low.X - BoxMarginMm, _low.Y - BoxMarginMm, _low.Z - BoxMarginMm };
                var high = new[] { _high.X + BoxMarginMm, _high.Y + BoxMarginMm, _high.Z + BoxMarginMm };
                for (var axis = 0; axis < 3; axis++)
                {
                    if (Math.Abs(delta[axis]) < 1e-12)
                    {
                        if (origin[axis] < low[axis] || origin[axis] > high[axis]) return false;
                        continue;
                    }
                    var t1 = (low[axis] - origin[axis]) / delta[axis];
                    var t2 = (high[axis] - origin[axis]) / delta[axis];
                    start = Math.Max(start, Math.Min(t1, t2));
                    finish = Math.Min(finish, Math.Max(t1, t2));
                    if (start > finish) return false;
                }
                return true;
            }

            public void EnsureScanned(string assemblyFullName)
            {
                if (_holes != null || _occurrence == null) return;
                try
                {
                    _holes = HoleScanner.Scan(_occurrence, onlyFaceIds: null, assemblyFullName);
                }
                catch (Exception ex) when (
                    ex is COMException ||
                    ex is InvalidOperationException ||
                    ex is InvalidCastException)
                {
                    _holes = new List<DetectedHole>();
                }
            }

            public void Dispose()
            {
                if (_holes != null)
                {
                    foreach (var hole in _holes) hole.Dispose();
                    _holes = null;
                }
                ComInterop.ReleaseOwned(ref _occurrence);
            }
        }

        /// <summary>Eje, extensión y caras planas perpendiculares de la pieza del vástago, en el ensamblaje.</summary>
        private sealed class ShaftGeometry
        {
            private readonly List<(double Position, GeometryVector3 Normal)> _planes;

            private ShaftGeometry(
                GeometryVector3 start,
                GeometryVector3 axis,
                double length,
                List<(double Position, GeometryVector3 Normal)> planes)
            {
                Start = start;
                Axis = axis;
                Low = 0;
                High = length;
                _planes = planes;
            }

            public GeometryVector3 Start { get; }

            public GeometryVector3 End => GeometryVector3.Along(Start, Axis, High);

            public GeometryVector3 Axis { get; }

            public double Low { get; }

            public double High { get; }

            public bool HasOpposingPlaneAt(double position, GeometryVector3 outward)
            {
                foreach (var plane in _planes)
                {
                    if (Math.Abs(plane.Position - position) > ContactToleranceMm) continue;
                    if (GeometryVector3.Dot(plane.Normal, outward) <= -MinimumParallelDot) return true;
                }
                return false;
            }

            /// <summary>
            /// Lee el vástago: las caras cilíndricas exteriores coaxiales con la pulsada y de su
            /// diámetro (una rosca puede partirlo) dan su extensión; los planos perpendiculares de la
            /// pieza, dónde está la cabeza.
            /// </summary>
            public static bool TryRead(DetectedShaft shaft, out ShaftGeometry geometry)
            {
                geometry = null!;
                if (!FaceGeometryReader.TryReadMatrix(shaft.Occurrence, out var matrix)) return false;

                object? clickedGeometry = null;
                object? bodyObject = null;
                object? facesObject = null;
                try
                {
                    clickedGeometry = shaft.Face.Geometry;
                    if (!(clickedGeometry is Cylinder clickedCylinder)) return false;
                    var clicked = FaceGeometryReader.DescribeCylinder(0, shaft.Face, clickedCylinder);
                    if (clicked == null || !clicked.AxisPoint.HasValue) return false;
                    var axis = clicked.Axis.Normalize();
                    var origin = clicked.AxisPoint.Value;

                    var low = clicked.ExtentStartMm ?? 0;
                    var high = clicked.ExtentEndMm ?? 0;
                    var planes = new List<(double, GeometryVector3)>();

                    bodyObject = IndexBasedScrewGeometryResolver.GetOwnedPartBody(shaft.Occurrence);
                    if (bodyObject is Body body)
                    {
                        facesObject = body.Faces[FeatureTopologyQueryTypeConstants.igQueryAll];
                        if (facesObject is Faces faces)
                        {
                            for (var index = 1; index <= faces.Count; index++)
                            {
                                object? faceObject = faces.Item(index);
                                object? faceGeometry = null;
                                try
                                {
                                    if (!(faceObject is Face face)) continue;
                                    faceGeometry = face.Geometry;
                                    if (faceGeometry is Cylinder cylinder)
                                    {
                                        var descriptor = FaceGeometryReader.DescribeCylinder(index, face, cylinder);
                                        if (descriptor == null || descriptor.IsOuter != true || !descriptor.AxisPoint.HasValue) continue;
                                        if (!descriptor.ExtentStartMm.HasValue || !descriptor.ExtentEndMm.HasValue) continue;
                                        if (Math.Abs(GeometryVector3.Dot(descriptor.Axis.Normalize(), axis)) < MinimumParallelDot) continue;
                                        if (Math.Abs(descriptor.RadiusMm - clicked.RadiusMm) > 0.5) continue;
                                        var start = GeometryVector3.Along(descriptor.AxisPoint.Value, descriptor.Axis.Normalize(), descriptor.ExtentStartMm.Value);
                                        var end = GeometryVector3.Along(descriptor.AxisPoint.Value, descriptor.Axis.Normalize(), descriptor.ExtentEndMm.Value);
                                        var offset = GeometryVector3.Subtract(start, origin);
                                        var radial = GeometryVector3.Along(offset, axis, -GeometryVector3.Dot(offset, axis));
                                        if (radial.Length > CoaxialToleranceMm) continue;
                                        var a = GeometryVector3.Dot(GeometryVector3.Subtract(start, origin), axis);
                                        var b = GeometryVector3.Dot(GeometryVector3.Subtract(end, origin), axis);
                                        low = Math.Min(low, Math.Min(a, b));
                                        high = Math.Max(high, Math.Max(a, b));
                                    }
                                    else if (faceGeometry is Plane plane)
                                    {
                                        var descriptor = FaceGeometryReader.DescribePlane(index, face, plane);
                                        if (descriptor == null || !descriptor.Point.HasValue) continue;
                                        if (Math.Abs(GeometryVector3.Dot(descriptor.OutwardNormal, axis)) < MinimumParallelDot) continue;
                                        planes.Add((GeometryVector3.Dot(GeometryVector3.Subtract(descriptor.Point.Value, origin), axis), descriptor.OutwardNormal));
                                    }
                                }
                                finally
                                {
                                    ComInterop.ReleaseOwned(ref faceGeometry);
                                    ComInterop.ReleaseOwned(ref faceObject);
                                }
                            }
                        }
                    }

                    var assemblyAxis = FaceGeometryReader.TransformDirection(matrix, axis).Normalize();
                    var assemblyStart = FaceGeometryReader.TransformPoint(matrix, GeometryVector3.Along(origin, axis, low));
                    var assemblyPlanes = planes
                        .Select(plane => (plane.Item1 - low, FaceGeometryReader.TransformDirection(matrix, plane.Item2).Normalize()))
                        .ToList();
                    geometry = new ShaftGeometry(assemblyStart, assemblyAxis, high - low, assemblyPlanes);
                    return true;
                }
                catch (COMException)
                {
                    return false;
                }
                finally
                {
                    ComInterop.ReleaseOwned(ref facesObject);
                    ComInterop.ReleaseOwned(ref bodyObject);
                    ComInterop.ReleaseOwned(ref clickedGeometry);
                }
            }
        }
    }

    internal static class HashSetExtensions
    {
        public static bool HasKey(this IReadOnlyCollection<string> keys, string key) =>
            keys is HashSet<string> set ? set.Contains(key) : keys.Contains(key);
    }
}
