using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeAssembly;
using SolidEdgeFramework;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Envuelve las llamadas a la API de Solid Edge: detección de los agujeros de la pieza u
    /// operación seleccionada, inserción del hardware (.par) como occurrence y restricción
    /// axial/planar contra el agujero. Los RCW adquiridos por esta capa tienen propiedad explícita; la instancia
    /// <see cref="Application"/> recibida del host siempre es prestada y nunca se libera aquí.
    /// </summary>
    /// <remarks>
    /// Esta clase recibe <see cref="Application"/> por parámetro; el add-in COM obtiene la instancia
    /// en <c>OnConnection</c> y se la inyecta. La clase no inicia ni localiza sesiones de Solid Edge.
    /// </remarks>
    public sealed class SolidEdgeHelper
    {
        private readonly IScrewGeometryResolver _screwGeometryResolver;
        private readonly IAppLogger _logger;

        public SolidEdgeHelper(IScrewGeometryResolver screwGeometryResolver)
            : this(screwGeometryResolver, NullAppLogger.Instance)
        {
        }

        public SolidEdgeHelper(IScrewGeometryResolver screwGeometryResolver, IAppLogger logger)
        {
            _screwGeometryResolver = screwGeometryResolver
                ?? throw new ArgumentNullException(nameof(screwGeometryResolver));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Detecta agujeros a partir de lo que devolvió el comando de selección: una occurrence
        /// (todos los agujeros de la pieza) o una <see cref="Reference"/> a una cara (los agujeros
        /// de la operación a la que pertenece esa cara). El objeto recibido es prestado.
        /// </summary>
        public IReadOnlyList<DetectedHole> DetectHoles(Application application, object located)
        {
            return DetectHoles(application, located, out _);
        }

        /// <summary>
        /// Igual que <see cref="DetectHoles(Application, object)"/>, pero informa de cuántos agujeros
        /// se descartaron por tener ya un vástago restringido a su eje (hardware ya colocado).
        /// </summary>
        public IReadOnlyList<DetectedHole> DetectHoles(
            Application application,
            object located,
            out int occupiedCount)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (located == null) throw new ArgumentNullException(nameof(located));

            occupiedCount = 0;
            AssemblyDocument? assembly = null;
            try
            {
                assembly = GetActiveAssemblyOwned(application);
                var identity = ReadIdentity(assembly);
                List<DetectedHole> holes;
                if (located is Occurrence occurrence)
                {
                    holes = HoleScanner.Scan(occurrence, onlyFaceIds: null, identity.FullName);
                    LogDetection("pieza", "todas", subOccurrences: 0, faceCount: 0, holes);
                }
                else if (located is Reference reference)
                {
                    holes = DetectHolesOfFeature(reference, identity.FullName);
                }
                else
                {
                    throw new InvalidOperationException(
                        L10n.T(
                            "The selection is neither a part nor a face of a part of the assembly.",
                            "La selección no es una pieza ni una cara de una pieza del ensamblaje.",
                            "De selectie is geen onderdeel en ook geen vlak van een onderdeel van de samenstelling.",
                            "Pilihan bukan bahagian dan bukan muka bahagian dalam pemasangan."));
                }

                using (var neighbours = new AxisNeighbors(assembly, identity.FullName))
                {
                    holes = neighbours.JoinStacks(holes);
                }
                occupiedCount = RemoveOccupied(assembly, holes);
                return holes;
            }
            catch (Exception ex)
            {
                LogDetectionFailure(ex);
                throw;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        /// <summary>
        /// Detecta lo que el usuario pulsó: la pared de un agujero da los agujeros de su operación;
        /// un vástago (cilindro exterior, roscado o no) da ese vástago, para tuercas y arandelas; otra
        /// cara de una pieza da todos los agujeros de la pieza. Los agujeros de piezas apiladas se
        /// juntan y los que ya tienen hardware se descartan. El objeto recibido es prestado.
        /// </summary>
        public DetectionResult DetectTargets(Application application, object located)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (located == null) throw new ArgumentNullException(nameof(located));
            if (located is Occurrence)
            {
                return new DetectionResult(DetectHoles(application, located, out var occupiedParts), null, occupiedParts);
            }
            if (!(located is Reference reference)) return new DetectionResult(DetectHoles(application, located, out _), null, 0);

            AssemblyDocument? assembly = null;
            SolidEdgeGeometry.Face? face = null;
            Occurrence? occurrence = null;
            object? geometry = null;
            try
            {
                assembly = GetActiveAssemblyOwned(application);
                var identity = ReadIdentity(assembly);
                ResolveLocatedFace(reference, out face, out occurrence);
                geometry = face.Geometry;
                if (geometry is SolidEdgeGeometry.Cylinder cylinder)
                {
                    var descriptor = FaceGeometryReader.DescribeCylinder(0, face, cylinder);
                    if (descriptor?.IsOuter == true)
                    {
                        var shaft = new DetectedShaft(
                            ComInterop.Duplicate(occurrence),
                            ComInterop.Duplicate(face),
                            identity.FullName,
                            occurrence.Name,
                            face.ID,
                            descriptor.EffectiveDiameterMm,
                            descriptor.ThreadDiameterMm.HasValue);
                        _logger.Info(
                            Guid.NewGuid().ToString("N"),
                            "detect",
                            "Vástago detectado.",
                            context: new Dictionary<string, string>
                            {
                                ["diameterMm"] = shaft.DiameterMm.ToString("0.###", CultureInfo.InvariantCulture),
                                ["threaded"] = shaft.IsThreaded ? "true" : "false",
                            });
                        return new DetectionResult(new List<DetectedHole>(), shaft, 0);
                    }
                    return new DetectionResult(DetectHoles(application, located, out var occupiedFeature), null, occupiedFeature);
                }

                // Otra cara de la pieza: todos sus agujeros.
                return new DetectionResult(DetectHoles(application, occurrence, out var occupied), null, occupied);
            }
            finally
            {
                ComInterop.ReleaseOwned(ref geometry);
                ComInterop.ReleaseOwned(ref occurrence);
                ComInterop.ReleaseOwned(ref face);
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        /// <summary>
        /// Busca dónde apoyar una tuerca o arandela en el vástago (la cara libre por donde sale de
        /// las piezas que atraviesa, o la arandela ya puesta) y crea sus referencias. Con dos lados
        /// posibles elige el que mira al usuario; <paramref name="flip"/> elige el otro.
        /// </summary>
        public CapturedHoleGeometry CreateShaftCapture(Application application, DetectedShaft shaft, bool flip)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (shaft == null) throw new ArgumentNullException(nameof(shaft));

            AssemblyDocument? assembly = null;
            Reference? axisReference = null;
            Reference? supportReference = null;
            List<ShaftSeat>? seats = null;
            try
            {
                assembly = GetActiveAssemblyOwned(application);
                var identity = ReadIdentity(assembly);
                if (!string.Equals(identity.FullName, shaft.AssemblyFullName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        L10n.T(
                            "The active assembly is not the one of the detection. Detect the holes again.",
                            "El ensamblaje activo no es el de la detección. Vuelva a detectar los agujeros.",
                            "De actieve samenstelling is niet die van de detectie. Detecteer de gaten opnieuw.",
                            "Pemasangan aktif bukan pemasangan pengesanan. Kesan lubang sekali lagi."));
                }

                using (var neighbours = new AxisNeighbors(assembly, identity.FullName))
                {
                    seats = neighbours.FindSeats(shaft);
                }
                if (seats.Count == 0)
                {
                    throw new InvalidOperationException(L10n.T(
                        "No free flat face was found where the shaft comes out of the parts it goes through, so nothing was placed. Drag the nut or washer to place it by hand.",
                        "No se encontró una cara plana libre por donde el vástago sale de las piezas que atraviesa, así que no se colocó nada. Arrastre la tuerca o arandela para colocarla a mano.",
                        "Er is geen vrij vlak gevonden waar de schacht uit de onderdelen komt die hij doorloopt, dus er is niets geplaatst. Sleep de moer of sluitring om die met de hand te plaatsen.",
                        "Tiada muka rata bebas ditemui di tempat batang keluar daripada bahagian yang dilaluinya, jadi tiada apa-apa diletakkan. Seret nat atau sesendal untuk meletakkannya secara manual."));
                }

                var towardsViewer = TryGetTowardsViewer(application);
                var ordered = seats
                    .OrderByDescending(seat => GeometryVector3.Dot(seat.OutwardNormal, towardsViewer))
                    .ToList();
                var chosen = flip && ordered.Count > 1 ? ordered[1] : ordered[0];

                axisReference = CreateOwnedReference(assembly, shaft.Occurrence, shaft.Face);
                supportReference = CreateOwnedReference(assembly, chosen.Occurrence, chosen.Face);
                var supportPoint = GeometryInterop.GetPointOnFace(chosen.Face);
                var result = new CapturedHoleGeometry(
                    axisReference,
                    supportReference,
                    supportPoint,
                    assembly,
                    identity.FullName,
                    shaft.DiameterMm,
                    chosen.OutwardNormal);
                axisReference = null;
                supportReference = null;
                assembly = null;
                return result;
            }
            finally
            {
                if (seats != null)
                {
                    foreach (var seat in seats) seat.Dispose();
                }
                ComInterop.ReleaseOwned(ref supportReference);
                ComInterop.ReleaseOwned(ref axisReference);
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        /// <summary>
        /// Crea las referencias de ensamblaje del agujero para restringir el hardware por el extremo
        /// indicado. El resultado pertenece al llamador.
        /// </summary>
        public CapturedHoleGeometry CreateCapture(Application application, DetectedHole hole, HoleEnd end)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (hole == null) throw new ArgumentNullException(nameof(hole));

            AssemblyDocument? assembly = null;
            Reference? axisReference = null;
            Reference? supportReference = null;
            try
            {
                assembly = GetActiveAssemblyOwned(application);
                var identity = ReadIdentity(assembly);
                if (!string.Equals(identity.FullName, hole.AssemblyFullName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        L10n.T(
                            "The active assembly is not the one of the detection. Detect the holes again.",
                            "El ensamblaje activo no es el de la detección. Vuelva a detectar los agujeros.",
                            "De actieve samenstelling is niet die van de detectie. Detecteer de gaten opnieuw.",
                            "Pemasangan aktif bukan pemasangan pengesanan. Kesan lubang sekali lagi."));
                }

                var supportFace = hole.GetSupportFace(end)
                    ?? throw new InvalidOperationException(L10n.T(
                        "The hole has no support face on that side.",
                        "El agujero no tiene cara de apoyo en ese lado.",
                        "Het gat heeft aan die kant geen steunvlak.",
                        "Lubang tidak mempunyai muka sokongan di sisi itu."));
                axisReference = CreateOwnedReference(assembly, hole.Occurrence, hole.AxisFace);
                supportReference = CreateOwnedReference(assembly, hole.GetSupportOccurrence(end), supportFace);
                var supportPoint = GeometryInterop.GetPointOnFace(supportFace);

                var result = new CapturedHoleGeometry(
                    axisReference,
                    supportReference,
                    supportPoint,
                    assembly,
                    identity.FullName,
                    hole.FitDiameterMm,
                    hole.GetSupportOutwardNormal(end));
                axisReference = null;
                supportReference = null;
                assembly = null;
                return result;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref supportReference);
                ComInterop.ReleaseOwned(ref axisReference);
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        /// <summary>
        /// Producto escalar del eje del agujero con la dirección hacia el observador de la vista
        /// activa: positivo si el extremo máximo del agujero mira al usuario. Cero si no se conoce.
        /// </summary>
        public static double GetAxisTowardsViewer(Application application, DetectedHole hole)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (hole == null) throw new ArgumentNullException(nameof(hole));
            return GeometryVector3.Dot(hole.AxisInAssembly, TryGetTowardsViewer(application));
        }

        /// <summary>Dirección unitaria hacia el observador de la vista activa; cero si no se conoce.</summary>
        private static GeometryVector3 TryGetTowardsViewer(Application application)
        {

            object? windowObject = null;
            object? viewObject = null;
            try
            {
                windowObject = application.ActiveWindow;
                if (!(windowObject is Window window)) return default;
                viewObject = window.View;
                if (!(viewObject is View view)) return default;

                view.GetCamera(
                    out var eyeX,
                    out var eyeY,
                    out var eyeZ,
                    out var targetX,
                    out var targetY,
                    out var targetZ,
                    out _,
                    out _,
                    out _,
                    out _,
                    out _);
                var towardsViewer = new GeometryVector3(eyeX - targetX, eyeY - targetY, eyeZ - targetZ);
                if (!towardsViewer.IsFinite || towardsViewer.Length <= 1e-12) return default;
                return towardsViewer.Normalize();
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
            {
                return default;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref viewObject);
                ComInterop.ReleaseOwned(ref windowObject);
            }
        }

        /// <summary>
        /// Quita de la lista los agujeros cuya cara de eje ya tiene una relación axial con un
        /// cilindro convexo (un vástago), para no colocar hardware dos veces en el mismo sitio. Una
        /// relación axial entre dos agujeros solo alinea piezas y no ocupa ninguno. Si las
        /// relaciones no pueden leerse no se descarta nada.
        /// </summary>
        private static int RemoveOccupied(AssemblyDocument assembly, List<DetectedHole> holes)
        {
            if (holes.Count == 0) return 0;

            HashSet<string> occupied;
            try
            {
                occupied = ReadAxialRelationKeys(assembly);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
            {
                return 0;
            }

            var removed = 0;
            for (var index = holes.Count - 1; index >= 0; index--)
            {
                if (!holes[index].StackKeys.Any(occupied.Contains)) continue;
                holes[index].Dispose();
                holes.RemoveAt(index);
                removed++;
            }
            return removed;
        }

        private static HashSet<string> ReadAxialRelationKeys(AssemblyDocument assembly)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            Relations3d? relations = null;
            try
            {
                relations = assembly.Relations3d;
                var count = relations.Count;
                for (var index = 1; index <= count; index++)
                {
                    object? item = null;
                    try
                    {
                        item = relations.Item(index);
                        if (item is AxialRelation3d axial)
                        {
                            var first = ReadAxialSide(axial, first: true);
                            var second = ReadAxialSide(axial, first: false);
                            if (first.Key != null && second.IsShank) keys.Add(first.Key);
                            if (second.Key != null && first.IsShank) keys.Add(second.Key);
                        }
                    }
                    catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
                    {
                        // Una relación ilegible no impide revisar las demás.
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref item);
                    }
                }
            }
            finally
            {
                ComInterop.ReleaseOwned(ref relations);
            }
            return keys;
        }

        /// <summary>
        /// Lee un lado de una relación axial: la clave de agujero de su cara y si esa cara es un
        /// cilindro convexo. Lo que no sea una cara de pieza devuelve clave nula.
        /// </summary>
        private static (string? Key, bool IsShank) ReadAxialSide(AxialRelation3d axial, bool first)
        {
            object? element = null;
            object? entity = null;
            object? geometry = null;
            Occurrence? occurrence = null;
            try
            {
                element = first ? axial.GetElement1(out _) : axial.GetElement2(out _);
                occurrence = first ? axial.Occurrence1 : axial.Occurrence2;
                if (!(element is Reference reference) || occurrence == null) return (null, false);
                entity = reference.Object;
                if (!(entity is SolidEdgeGeometry.Face face)) return (null, false);

                var key = DetectedHole.CreateKey(occurrence.Name, face.ID);
                geometry = face.Geometry;
                var isShank = geometry is SolidEdgeGeometry.Cylinder cylinder
                    && FaceGeometryReader.DescribeCylinder(0, face, cylinder)?.IsOuter == true;
                return (key, isShank);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
            {
                // Elementos que no son caras de una pieza (planos, ejes) no ocupan agujeros.
                return (null, false);
            }
            finally
            {
                ComInterop.ReleaseOwned(ref geometry);
                ComInterop.ReleaseOwned(ref entity);
                ComInterop.ReleaseOwned(ref occurrence);
                ComInterop.ReleaseOwned(ref element);
            }
        }

        private List<DetectedHole> DetectHolesOfFeature(Reference reference, string assemblyFullName)
        {
            SolidEdgeGeometry.Face? face = null;
            Occurrence? occurrence = null;
            try
            {
                ResolveLocatedFace(reference, out face, out occurrence);
                var faceIds = HoleScanner.ReadFeatureFaceIds(face, out var feature);
                var holes = HoleScanner.Scan(occurrence, faceIds, assemblyFullName);
                LogDetection("operación", feature, 0, faceIds.Count, holes);
                return holes;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref occurrence);
                ComInterop.ReleaseOwned(ref face);
            }
        }

        /// <summary>
        /// Cara pulsada y pieza del ensamblaje activo que la contiene; ambas pertenecen al llamador.
        /// Rechaza las caras de piezas dentro de subconjuntos.
        /// </summary>
        private static void ResolveLocatedFace(
            Reference reference,
            out SolidEdgeGeometry.Face face,
            out Occurrence occurrence)
        {
            SolidEdgeGeometry.Face? ownedFace = null;
            object? topOccurrence = null;
            Array path = Array.CreateInstance(typeof(object), 0);
            try
            {
                SolidEdgeGeometry.Face? face_ = null;
                object? entity = reference.Object;
                face_ = entity as SolidEdgeGeometry.Face;
                ownedFace = face_;
                if (face_ == null)
                {
                    ComInterop.ReleaseOwned(ref entity);
                    throw new InvalidOperationException(L10n.T(
                        "Click a face of the hole.",
                        "Haga clic sobre una cara del agujero.",
                        "Klik op een vlak van het gat.",
                        "Klik pada muka lubang."));
                }

                reference.GetOccurrencesInPath(out topOccurrence, out var subOccurrences, out _, ref path);
                if (!(topOccurrence is Occurrence top))
                {
                    throw new InvalidOperationException(L10n.T(
                        "Solid Edge did not return the part of the selected face.",
                        "Solid Edge no devolvió la pieza de la cara seleccionada.",
                        "Solid Edge gaf het onderdeel van het geselecteerde vlak niet terug.",
                        "Solid Edge tidak memulangkan bahagian bagi muka yang dipilih."));
                }
                if (subOccurrences > 0 || top.Subassembly)
                {
                    throw new InvalidOperationException(
                        L10n.T(
                            "The face belongs to a part inside a subassembly. For now, holes are only detected in parts of the active assembly.",
                            "La cara pertenece a una pieza dentro de un subconjunto. De momento solo se detectan agujeros en piezas del ensamblaje activo.",
                            "Het vlak hoort bij een onderdeel binnen een subsamenstelling. Voorlopig worden gaten alleen gedetecteerd in onderdelen van de actieve samenstelling.",
                            "Muka itu milik bahagian di dalam subpemasangan. Buat masa ini, lubang hanya dikesan dalam bahagian pemasangan aktif."));
                }

                face = face_;
                occurrence = top;
                ownedFace = null;
                topOccurrence = null;
            }
            finally
            {
                ComInterop.ReleaseOwnedItems(path);
                ComInterop.ReleaseOwned(ref topOccurrence);
                ComInterop.ReleaseOwned(ref ownedFace);
            }
        }

        private static Reference CreateOwnedReference(
            AssemblyDocument assembly,
            Occurrence occurrence,
            SolidEdgeGeometry.Face face)
        {
            object? created = null;
            try
            {
                created = assembly.CreateReference(occurrence, face);
                if (!(created is Reference reference))
                {
                    throw new InvalidOperationException(L10n.T(
                        "Solid Edge did not return a valid assembly Reference.",
                        "Solid Edge no devolvió una Reference de ensamblaje válida.",
                        "Solid Edge gaf geen geldige Reference van de samenstelling terug.",
                        "Solid Edge tidak memulangkan Reference pemasangan yang sah."));
                }
                created = null;
                return reference;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref created);
            }
        }

        private void LogDetection(
            string scope,
            string feature,
            int subOccurrences,
            int faceCount,
            IReadOnlyList<DetectedHole> holes)
        {
            try
            {
                var summary = new List<string>();
                foreach (var hole in holes)
                {
                    summary.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "Ø{0:0.###}x{1:0.##} apoyoMin={2} apoyoMax={3} anchoMin={4} anchoMax={5} eje=({6:0.###},{7:0.###},{8:0.###})",
                        hole.DiameterMm,
                        hole.DepthMm,
                        hole.HasSupportAtMinimum,
                        hole.HasSupportAtMaximum,
                        hole.WiderAtMinimum,
                        hole.WiderAtMaximum,
                        hole.AxisInAssembly.X,
                        hole.AxisInAssembly.Y,
                        hole.AxisInAssembly.Z));
                }
                _logger.Info(
                    Guid.NewGuid().ToString("N"),
                    "detect",
                    "Detección de agujeros completada.",
                    context: new Dictionary<string, string>
                    {
                        ["scope"] = scope,
                        ["feature"] = feature,
                        ["subOccurrences"] = subOccurrences.ToString(CultureInfo.InvariantCulture),
                        ["featureFaces"] = faceCount.ToString(CultureInfo.InvariantCulture),
                        ["holes"] = holes.Count.ToString(CultureInfo.InvariantCulture),
                        ["detail"] = string.Join(" | ", summary),
                    });
            }
            catch (Exception)
            {
                // El diagnóstico no puede alterar la detección.
            }
        }

        private void LogDetectionFailure(Exception exception)
        {
            try
            {
                _logger.Error(Guid.NewGuid().ToString("N"), "detect", "La detección de agujeros falló.", exception);
            }
            catch (Exception)
            {
                // El diagnóstico no puede alterar la detección.
            }
        }

        /// <summary>Inicia una inserción provisional, inicialmente grounded y todavía no confirmada.</summary>
        public InsertionSession BeginInsertion(Application application, string localParPath)
        {
            return BeginInsertion(application, localParPath, Guid.NewGuid().ToString("N"));
        }

        /// <summary>Inicia una inserción provisional asociada al identificador de diagnóstico indicado.</summary>
        public InsertionSession BeginInsertion(
            Application application,
            string localParPath,
            string operationId)
        {
            return BeginInsertion(application, localParPath, operationId, _screwGeometryResolver);
        }

        /// <summary>
        /// Como la anterior, con otro resolutor de caras del hardware: <see cref="RingGeometryResolver"/>
        /// para tuercas y arandelas en un vástago.
        /// </summary>
        public InsertionSession BeginInsertion(
            Application application,
            string localParPath,
            string operationId,
            IScrewGeometryResolver resolver)
        {
            if (resolver == null) throw new ArgumentNullException(nameof(resolver));
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (string.IsNullOrWhiteSpace(localParPath))
            {
                throw new ArgumentException("La ruta del archivo .par no puede estar vacía.", nameof(localParPath));
            }
            if (string.IsNullOrWhiteSpace(operationId))
            {
                throw new ArgumentException("El identificador de operación no puede estar vacío.", nameof(operationId));
            }

            AssemblyDocument? assembly = null;
            Occurrences? occurrences = null;
            Occurrence? occurrence = null;
            Relations3d? relations = null;
            var transferred = false;
            try
            {
                assembly = GetActiveAssemblyOwned(application);
                var identity = ReadIdentity(assembly);
                occurrences = assembly.Occurrences;
                occurrence = occurrences.AddByFilename(localParPath, Type.Missing);
                relations = assembly.Relations3d;

                var session = new InsertionSession(
                    assembly,
                    occurrences,
                    occurrence,
                    relations,
                    identity.FullName,
                    resolver,
                    _logger,
                    operationId);
                assembly = null;
                occurrences = null;
                occurrence = null;
                relations = null;
                transferred = true;
                return session;
            }
            catch (Exception ex)
            {
                if (occurrence != null)
                {
                    var cleanupDiagnostics = new System.Collections.Generic.List<Exception>();
                    var occurrenceDeleted = false;
                    try
                    {
                        occurrence.Delete();
                        occurrenceDeleted = true;
                    }
                    catch (Exception cleanupException)
                    {
                        cleanupDiagnostics.Add(new InvalidOperationException(
                            L10n.T(
                                "The occurrence created before BeginInsertion failed could not be deleted.",
                                "No se pudo eliminar la occurrence creada antes de fallar BeginInsertion.",
                                "De occurrence die is gemaakt voordat BeginInsertion mislukte, kon niet worden verwijderd.",
                                "Occurrence yang dicipta sebelum BeginInsertion gagal tidak dapat dipadam."),
                            cleanupException));
                    }

                    var rollback = new RollbackResult(cleanupDiagnostics.ToArray(), occurrenceDeleted);
                    if (!rollback.CleanupComplete)
                    {
                        throw new InsertionOperationException(ex, rollback);
                    }
                }
                throw;
            }
            finally
            {
                if (!transferred)
                {
                    ComInterop.ReleaseOwned(ref relations);
                    ComInterop.ReleaseOwned(ref occurrence);
                    ComInterop.ReleaseOwned(ref occurrences);
                    ComInterop.ReleaseOwned(ref assembly);
                }
            }
        }

        /// <summary>Lee directorio e identidad del ensamblaje activo guardado.</summary>
        public static AssemblyIdentity GetActiveAssemblyIdentity(Application application)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            AssemblyDocument? assembly = null;
            try
            {
                assembly = GetActiveAssemblyOwned(application);
                return ReadIdentity(assembly);
            }
            finally
            {
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        /// <summary>Directorio del ensamblaje activo, o null si todavía no ha sido guardado.</summary>
        public static string? GetActiveAssemblyDirectory(Application application)
        {
            try
            {
                return GetActiveAssemblyIdentity(application).Directory;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>Alias compatible; devuelve el directorio, no una ruta de archivo.</summary>
        public static string? GetActiveAssemblyPath(Application application)
        {
            return GetActiveAssemblyDirectory(application);
        }

        internal static AssemblyDocument GetActiveAssemblyOwned(Application application)
        {
            var documentType = application.ActiveDocumentType;
            if (documentType != SolidEdgeFramework.DocumentTypeConstants.igAssemblyDocument &&
                documentType != SolidEdgeFramework.DocumentTypeConstants.igSyncAssemblyDocument &&
                documentType != SolidEdgeFramework.DocumentTypeConstants.igWeldmentAssemblyDocument)
            {
                throw new InvalidOperationException(L10n.T(
                    "The active document is not a supported assembly.",
                    "El documento activo no es un ensamblaje compatible.",
                    "Het actieve document is geen ondersteunde samenstelling.",
                    "Dokumen aktif bukan pemasangan yang disokong."));
            }

            object? activeDocument = null;
            try
            {
                activeDocument = application.ActiveDocument;
                if (!(activeDocument is AssemblyDocument assembly))
                {
                    throw new InvalidOperationException(L10n.T(
                        "Solid Edge did not return a valid AssemblyDocument.",
                        "Solid Edge no devolvió un AssemblyDocument válido.",
                        "Solid Edge gaf geen geldig AssemblyDocument terug.",
                        "Solid Edge tidak memulangkan AssemblyDocument yang sah."));
                }
                activeDocument = null;
                return assembly;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref activeDocument);
            }
        }

        private static AssemblyIdentity ReadIdentity(AssemblyDocument assembly)
        {
            var directory = assembly.Path;
            var fullName = assembly.FullName;
            if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fullName))
            {
                throw new InvalidOperationException(L10n.T(
                    "Save the assembly before inserting hardware.",
                    "Guarde el ensamblaje antes de insertar hardware.",
                    "Sla de samenstelling op voordat u hardware invoegt.",
                    "Simpan pemasangan sebelum memasukkan perkakasan."));
            }
            return new AssemblyIdentity(directory, fullName);
        }
    }
}
