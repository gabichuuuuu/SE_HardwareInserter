using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeAssembly;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Agujero detectado en una pieza del ensamblaje: la cara cilíndrica por donde pasa el vástago
    /// y, en cada extremo, la cara plana donde puede asentar la cabeza. Posee sus objetos COM.
    /// </summary>
    public sealed class DetectedHole : IDisposable
    {
        private Occurrence? _occurrence;
        private Face? _axisFace;
        private Face? _supportAtMinimum;
        private Face? _supportAtMaximum;
        private Occurrence? _supportOccurrenceAtMinimum;
        private Occurrence? _supportOccurrenceAtMaximum;
        private readonly HashSet<string> _stackKeys = new HashSet<string>(StringComparer.Ordinal);

        internal DetectedHole(
            Occurrence occurrence,
            Face axisFace,
            Face? supportAtMinimum,
            Face? supportAtMaximum,
            string assemblyFullName,
            string occurrenceName,
            int axisFaceId,
            HoleCandidate candidate,
            GeometryVector3 axisInAssembly,
            double? threadDiameterMm,
            GeometryVector3 minimumPointInAssembly,
            GeometryVector3 maximumPointInAssembly)
        {
            _occurrence = occurrence ?? throw new ArgumentNullException(nameof(occurrence));
            _axisFace = axisFace ?? throw new ArgumentNullException(nameof(axisFace));
            _supportAtMinimum = supportAtMinimum;
            _supportAtMaximum = supportAtMaximum;
            AssemblyFullName = assemblyFullName;
            OccurrenceName = occurrenceName;
            Key = CreateKey(occurrenceName, axisFaceId);
            DiameterMm = candidate.DiameterMm;
            DepthMm = candidate.Maximum - candidate.Minimum;
            WiderAtMinimum = candidate.WiderAtMinimum;
            WiderAtMaximum = candidate.WiderAtMaximum;
            AxisInAssembly = axisInAssembly;
            ThreadDiameterMm = threadDiameterMm;
            MinimumPointInAssembly = minimumPointInAssembly;
            MaximumPointInAssembly = maximumPointInAssembly;
            _stackKeys.Add(Key);
        }

        /// <summary>Identidad estable del agujero dentro del ensamblaje, para no detectarlo dos veces.</summary>
        public string Key { get; }

        /// <summary>Clave de un agujero a partir de su occurrence y del identificador de su cara de eje.</summary>
        internal static string CreateKey(string occurrenceName, int axisFaceId) =>
            occurrenceName + "|" + axisFaceId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Ruta del ensamblaje donde se detectó.</summary>
        public string AssemblyFullName { get; }

        /// <summary>Nombre de la occurrence que contiene el agujero.</summary>
        public string OccurrenceName { get; }

        public double DiameterMm { get; }

        /// <summary>Diámetro nominal de la rosca si el agujero es roscado; null si es de paso.</summary>
        public double? ThreadDiameterMm { get; }

        /// <summary>Roscado o de paso: decide qué tornillos entran.</summary>
        public FitTargetKind FitKind => ThreadDiameterMm.HasValue ? FitTargetKind.TappedHole : FitTargetKind.ClearanceHole;

        /// <summary>Diámetro con el que se comprueba el encaje: la rosca nominal o la pared.</summary>
        public double FitDiameterMm => ThreadDiameterMm ?? DiameterMm;

        /// <summary>
        /// Punto del eje, en el ensamblaje y en mm, donde queda el apoyo del extremo mínimo (o el
        /// final de la pared si no hay apoyo).
        /// </summary>
        public GeometryVector3 MinimumPointInAssembly { get; }

        /// <summary>Como <see cref="MinimumPointInAssembly"/>, en el extremo máximo.</summary>
        public GeometryVector3 MaximumPointInAssembly { get; }

        /// <summary>
        /// Claves de los agujeros de otras piezas que continúan este (piezas apiladas), incluida la
        /// suya. Si alguno ya tiene hardware, este también.
        /// </summary>
        public IReadOnlyCollection<string> StackKeys => _stackKeys;

        /// <summary>True si el agujero continúa en otras piezas.</summary>
        public bool IsStacked => _stackKeys.Count > 1;

        /// <summary>Longitud del tramo cilíndrico del agujero.</summary>
        public double DepthMm { get; }

        public bool WiderAtMinimum { get; }

        public bool WiderAtMaximum { get; }

        public bool HasCounterbore => WiderAtMinimum || WiderAtMaximum;

        public bool HasSupportAtMinimum => _supportAtMinimum != null;

        public bool HasSupportAtMaximum => _supportAtMaximum != null;

        /// <summary>True si al menos un extremo tiene una cara plana donde asentar la cabeza.</summary>
        public bool CanBeConstrained => HasSupportAtMinimum || HasSupportAtMaximum;

        /// <summary>Eje unitario en coordenadas del ensamblaje, del extremo mínimo al máximo.</summary>
        public GeometryVector3 AxisInAssembly { get; }

        /// <summary>Normal exterior, en el ensamblaje, de la cara de apoyo del extremo indicado.</summary>
        public GeometryVector3 GetSupportOutwardNormal(HoleEnd end) =>
            end == HoleEnd.Maximum
                ? AxisInAssembly
                : new GeometryVector3(-AxisInAssembly.X, -AxisInAssembly.Y, -AxisInAssembly.Z);

        internal Occurrence Occurrence => _occurrence ?? throw new ObjectDisposedException(nameof(DetectedHole));

        internal Face AxisFace => _axisFace ?? throw new ObjectDisposedException(nameof(DetectedHole));

        internal Face? GetSupportFace(HoleEnd end) =>
            end == HoleEnd.Maximum ? _supportAtMaximum : _supportAtMinimum;

        /// <summary>Occurrence de la cara de apoyo del extremo: la propia o la de la pieza apilada.</summary>
        internal Occurrence GetSupportOccurrence(HoleEnd end) =>
            (end == HoleEnd.Maximum ? _supportOccurrenceAtMaximum : _supportOccurrenceAtMinimum) ?? Occurrence;

        internal GeometryVector3 GetEndPoint(HoleEnd end) =>
            end == HoleEnd.Maximum ? MaximumPointInAssembly : MinimumPointInAssembly;

        internal void AddStackKey(string key) => _stackKeys.Add(key);

        /// <summary>
        /// Sustituye el apoyo de un extremo por el de la pieza que cierra la pila, o lo quita si la
        /// pila acaba sin cara libre. Toma la propiedad de los objetos recibidos.
        /// </summary>
        internal void ReplaceSupport(HoleEnd end, Face? face, Occurrence? occurrence)
        {
            if (end == HoleEnd.Maximum)
            {
                ComInterop.ReleaseOwned(ref _supportAtMaximum);
                ComInterop.ReleaseOwned(ref _supportOccurrenceAtMaximum);
                _supportAtMaximum = face;
                _supportOccurrenceAtMaximum = occurrence;
            }
            else
            {
                ComInterop.ReleaseOwned(ref _supportAtMinimum);
                ComInterop.ReleaseOwned(ref _supportOccurrenceAtMinimum);
                _supportAtMinimum = face;
                _supportOccurrenceAtMinimum = occurrence;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            ComInterop.ReleaseOwned(ref _supportOccurrenceAtMaximum);
            ComInterop.ReleaseOwned(ref _supportOccurrenceAtMinimum);
            ComInterop.ReleaseOwned(ref _supportAtMaximum);
            ComInterop.ReleaseOwned(ref _supportAtMinimum);
            ComInterop.ReleaseOwned(ref _axisFace);
            ComInterop.ReleaseOwned(ref _occurrence);
        }
    }

    /// <summary>Recorre el cuerpo de una pieza y devuelve sus agujeros con sus caras de apoyo.</summary>
    internal static class HoleScanner
    {
        private const double EndToleranceMm = 0.05;
        private static readonly double MinimumParallelDot = Math.Cos(Math.PI / 180.0);

        /// <summary>
        /// Devuelve los agujeros de la pieza. Con <paramref name="onlyFaceIds"/> se limita a los
        /// agujeros que tienen alguna cara con esos identificadores (los de una operación).
        /// </summary>
        public static List<DetectedHole> Scan(
            Occurrence occurrence,
            ISet<int>? onlyFaceIds,
            string assemblyFullName)
        {
            if (occurrence == null) throw new ArgumentNullException(nameof(occurrence));
            if (occurrence.Subassembly)
            {
                throw new InvalidOperationException(
                    L10n.T(
                        "The selection is a subassembly. Select a part of the active assembly.",
                        "La selección es un subconjunto. Seleccione una pieza del ensamblaje activo.",
                        "De selectie is een subsamenstelling. Selecteer een onderdeel van de actieve samenstelling.",
                        "Pilihan ialah subpemasangan. Pilih bahagian daripada pemasangan aktif."));
            }
            if (!FaceGeometryReader.TryReadMatrix(occurrence, out var matrix))
            {
                throw new InvalidOperationException(L10n.T(
                    "Solid Edge did not return the position of the selected part.",
                    "Solid Edge no devolvió la posición de la pieza seleccionada.",
                    "Solid Edge gaf de positie van het geselecteerde onderdeel niet terug.",
                    "Solid Edge tidak memulangkan kedudukan bahagian yang dipilih."));
            }

            var occurrenceName = occurrence.Name;
            object? bodyObject = null;
            object? facesObject = null;
            var walls = new Dictionary<int, Face>();
            var descriptors = new List<CylinderFaceDescriptor>();
            var threads = new Dictionary<int, double>();
            var result = new List<DetectedHole>();
            var completed = false;
            try
            {
                bodyObject = IndexBasedScrewGeometryResolver.GetOwnedPartBody(occurrence);
                if (!(bodyObject is Body body))
                {
                    throw new InvalidOperationException(L10n.T(
                        "The selected part has no readable design body.",
                        "La pieza seleccionada no tiene un cuerpo de diseño legible.",
                        "Het geselecteerde onderdeel heeft geen leesbaar ontwerplichaam.",
                        "Bahagian yang dipilih tidak mempunyai jasad reka bentuk yang boleh dibaca."));
                }
                facesObject = body.Faces[FeatureTopologyQueryTypeConstants.igQueryAll];
                if (!(facesObject is Faces faces))
                {
                    throw new InvalidOperationException(L10n.T(
                        "Solid Edge did not return the faces of the selected part.",
                        "Solid Edge no devolvió las caras de la pieza seleccionada.",
                        "Solid Edge gaf de vlakken van het geselecteerde onderdeel niet terug.",
                        "Solid Edge tidak memulangkan muka bahagian yang dipilih."));
                }

                for (var index = 1; index <= faces.Count; index++)
                {
                    object? faceObject = faces.Item(index);
                    object? geometry = null;
                    var retained = false;
                    try
                    {
                        if (!(faceObject is Face face)) continue;
                        geometry = face.Geometry;
                        if (!(geometry is Cylinder cylinder)) continue;

                        var descriptor = FaceGeometryReader.DescribeCylinder(index, face, cylinder);
                        if (descriptor == null || descriptor.IsOuter != false) continue;
                        if (descriptor.ThreadDiameterMm.HasValue) threads[index] = descriptor.ThreadDiameterMm.Value;
                        walls.Add(index, face);
                        descriptors.Add(descriptor);
                        retained = true;
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref geometry);
                        if (!retained) ComInterop.ReleaseOwned(ref faceObject);
                    }
                }

                foreach (var candidate in HoleGrouper.Group(descriptors))
                {
                    var holeFaces = candidate.FaceSourceIndices.Select(index => walls[index]).ToList();
                    var holeFaceIds = new HashSet<int>(holeFaces.Select(face => face.ID));
                    if (onlyFaceIds != null && !holeFaceIds.Overlaps(onlyFaceIds)) continue;

                    var axisInAssembly = FaceGeometryReader.TransformDirection(matrix, candidate.Axis);
                    if (!axisInAssembly.IsFinite || axisInAssembly.Length <= 1e-9) continue;

                    var search = new SupportSearch(candidate, holeFaceIds);
                    Occurrence? ownedOccurrence = null;
                    try
                    {
                        foreach (var holeFace in holeFaces) search.Visit(holeFace, depth: 0);

                        var axisIndex = candidate.FaceSourceIndices[0];
                        var axisFace = walls[axisIndex];
                        var thread = candidate.FaceSourceIndices
                            .Select(index => threads.TryGetValue(index, out var value) ? value : (double?)null)
                            .FirstOrDefault(value => value.HasValue);
                        var minimumPosition = search.MinimumPosition ?? candidate.Minimum;
                        var maximumPosition = search.MaximumPosition ?? candidate.Maximum;
                        var minimumPoint = FaceGeometryReader.TransformPoint(
                            matrix, GeometryVector3.Along(candidate.Origin, candidate.Axis, minimumPosition));
                        var maximumPoint = FaceGeometryReader.TransformPoint(
                            matrix, GeometryVector3.Along(candidate.Origin, candidate.Axis, maximumPosition));
                        ownedOccurrence = ComInterop.Duplicate(occurrence);
                        var detected = new DetectedHole(
                            ownedOccurrence,
                            axisFace,
                            search.AtMinimum,
                            search.AtMaximum,
                            assemblyFullName,
                            occurrenceName,
                            axisFace.ID,
                            candidate,
                            axisInAssembly.Normalize(),
                            thread,
                            minimumPoint,
                            maximumPoint);
                        ownedOccurrence = null;
                        walls.Remove(axisIndex);
                        search.Transfer();
                        result.Add(detected);
                    }
                    finally
                    {
                        search.Release();
                        ComInterop.ReleaseOwned(ref ownedOccurrence);
                    }
                }

                completed = true;
                return result;
            }
            finally
            {
                if (!completed)
                {
                    foreach (var hole in result) hole.Dispose();
                }
                foreach (var wall in walls.Values)
                {
                    Face? owned = wall;
                    ComInterop.ReleaseOwned(ref owned);
                }
                ComInterop.ReleaseOwned(ref facesObject);
                ComInterop.ReleaseOwned(ref bodyObject);
            }
        }

        /// <summary>
        /// Identificadores de las caras de la operación a la que pertenece la cara indicada, incluida
        /// ella misma. Si la operación no puede leerse, solo se devuelve la cara.
        /// </summary>
        public static HashSet<int> ReadFeatureFaceIds(Face face, out string featureDescription)
        {
            if (face == null) throw new ArgumentNullException(nameof(face));

            var ids = new HashSet<int> { face.ID };
            featureDescription = "desconocida";
            object? feature = null;
            object? facesObject = null;
            try
            {
                feature = face.Parent;
                if (feature == null || feature is Body) return ids;

                featureDescription = ReadName(feature);
                facesObject = feature.GetType().InvokeMember(
                    "Faces",
                    BindingFlags.GetProperty,
                    binder: null,
                    target: feature,
                    args: new object[] { (int)FeatureTopologyQueryTypeConstants.igQueryAll });
                if (!(facesObject is Faces faces)) return ids;

                for (var index = 1; index <= faces.Count; index++)
                {
                    object? item = faces.Item(index);
                    try
                    {
                        if (item is Face featureFace) ids.Add(featureFace.ID);
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref item);
                    }
                }
                return ids;
            }
            catch (Exception ex) when (
                ex is COMException ||
                ex is TargetInvocationException ||
                ex is MissingMemberException ||
                ex is InvalidCastException ||
                ex is ArgumentException)
            {
                // Sin operación legible se trabaja solo con el agujero de la cara pulsada.
                featureDescription += " (sin caras legibles: " + ex.GetType().Name + ")";
                return ids;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref facesObject);
                ComInterop.ReleaseOwned(ref feature);
            }
        }

        private static string ReadName(object feature)
        {
            try
            {
                var name = feature.GetType().InvokeMember(
                    "Name",
                    BindingFlags.GetProperty,
                    binder: null,
                    target: feature,
                    args: null);
                return Convert.ToString(name, System.Globalization.CultureInfo.InvariantCulture) ?? "sin nombre";
            }
            catch (Exception ex) when (
                ex is COMException ||
                ex is TargetInvocationException ||
                ex is MissingMemberException)
            {
                return "sin nombre";
            }
        }

        /// <summary>
        /// Busca, entre las caras vecinas de la pared del agujero, la cara plana perpendicular al eje
        /// de cada extremo. Un chaflán o redondeo de la boca se atraviesa una vez.
        /// </summary>
        private sealed class SupportSearch
        {
            private readonly HoleCandidate _hole;
            private readonly HashSet<int> _visited;
            private readonly double _reachMm;
            private Face? _atMinimum;
            private Face? _atMaximum;
            private double _minimumDistance = double.MaxValue;
            private double _maximumDistance = double.MaxValue;

            public SupportSearch(HoleCandidate hole, IEnumerable<int> holeFaceIds)
            {
                _hole = hole;
                _visited = new HashSet<int>(holeFaceIds);
                _reachMm = Math.Max(1.5, hole.DiameterMm * 0.6);
            }

            public Face? AtMinimum => _atMinimum;

            public Face? AtMaximum => _atMaximum;

            /// <summary>Posición a lo largo del eje del apoyo mínimo, o null si no hay.</summary>
            public double? MinimumPosition { get; private set; }

            /// <summary>Posición a lo largo del eje del apoyo máximo, o null si no hay.</summary>
            public double? MaximumPosition { get; private set; }

            /// <summary>Cede las caras encontradas a quien las haya recogido.</summary>
            public void Transfer()
            {
                _atMinimum = null;
                _atMaximum = null;
            }

            public void Release()
            {
                ComInterop.ReleaseOwned(ref _atMinimum);
                ComInterop.ReleaseOwned(ref _atMaximum);
            }

            public void Visit(Face face, int depth)
            {
                object? edgesObject = null;
                try
                {
                    edgesObject = face.Edges;
                    if (!(edgesObject is Edges edges)) return;

                    for (var edgeIndex = 1; edgeIndex <= edges.Count; edgeIndex++)
                    {
                        object? edgeObject = edges.Item(edgeIndex);
                        try
                        {
                            if (!(edgeObject is Edge edge)) continue;

                            Array adjacent = Array.CreateInstance(typeof(object), 0);
                            edge.GetFaces(out _, ref adjacent);
                            if (adjacent == null) continue;

                            foreach (var entry in adjacent)
                            {
                                object? item = entry;
                                try
                                {
                                    if (item is Face neighbour && Consider(neighbour, depth)) item = null;
                                }
                                finally
                                {
                                    ComInterop.ReleaseOwned(ref item);
                                }
                            }
                        }
                        finally
                        {
                            ComInterop.ReleaseOwned(ref edgeObject);
                        }
                    }
                }
                catch (COMException)
                {
                    // Una cara sin aristas legibles no aporta apoyo; el extremo queda sin cara.
                }
                finally
                {
                    ComInterop.ReleaseOwned(ref edgesObject);
                }
            }

            /// <summary>Devuelve true si la cara queda retenida como apoyo.</summary>
            private bool Consider(Face neighbour, int depth)
            {
                if (!_visited.Add(neighbour.ID)) return false;

                object? geometry = null;
                try
                {
                    geometry = neighbour.Geometry;
                    if (geometry is Plane plane) return TryKeep(neighbour, plane, depth);
                    if (depth == 0 && (geometry is Cone || geometry is Torus)) Visit(neighbour, depth + 1);
                    return false;
                }
                finally
                {
                    ComInterop.ReleaseOwned(ref geometry);
                }
            }

            private bool TryKeep(Face neighbour, Plane plane, int depth)
            {
                var descriptor = FaceGeometryReader.DescribePlane(0, neighbour, plane);
                if (descriptor == null || !descriptor.Point.HasValue) return false;

                var alignment = GeometryVector3.Dot(descriptor.OutwardNormal, _hole.Axis);
                if (Math.Abs(alignment) < MinimumParallelDot) return false;

                var position = GeometryVector3.Dot(
                    GeometryVector3.Subtract(descriptor.Point.Value, _hole.Origin),
                    _hole.Axis);
                var allowance = depth == 0 ? EndToleranceMm : _reachMm;

                // El apoyo mira hacia fuera del agujero; el fondo de un agujero ciego mira hacia dentro.
                if (alignment > 0)
                {
                    var distance = position - _hole.Maximum;
                    if (distance < -EndToleranceMm || distance > allowance) return false;
                    if (_atMaximum != null && Math.Abs(distance) >= _maximumDistance) return false;
                    ComInterop.ReleaseOwned(ref _atMaximum);
                    _atMaximum = neighbour;
                    _maximumDistance = Math.Abs(distance);
                    MaximumPosition = position;
                    return true;
                }
                else
                {
                    var distance = _hole.Minimum - position;
                    if (distance < -EndToleranceMm || distance > allowance) return false;
                    if (_atMinimum != null && Math.Abs(distance) >= _minimumDistance) return false;
                    ComInterop.ReleaseOwned(ref _atMinimum);
                    _atMinimum = neighbour;
                    _minimumDistance = Math.Abs(distance);
                    MinimumPosition = position;
                    return true;
                }
            }
        }
    }
}
