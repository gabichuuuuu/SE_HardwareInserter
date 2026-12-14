using System;
using System.Collections.Generic;
using System.Linq;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeAssembly;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Adapta la topología COM a descriptores administrados y delega la decisión en
    /// <see cref="FastenerGeometryClassifier"/>. Una topología no soportada no se elige en silencio.
    /// </summary>
    /// <remarks>
    /// La descripción de cada cara (extensión, normal exterior, concavidad) la produce
    /// <see cref="FaceGeometryReader"/>; aquí solo se recorre el cuerpo y se conserva la propiedad
    /// de las caras elegidas.
    /// </remarks>
    public sealed class IndexBasedScrewGeometryResolver : IScrewGeometryResolver
    {
        private readonly FastenerGeometryClassifier _classifier = new FastenerGeometryClassifier();

        public ScrewGeometryResolution Resolve(Occurrence screwOccurrence, double holeDiameterMm)
        {
            if (screwOccurrence == null) throw new ArgumentNullException(nameof(screwOccurrence));
            if (double.IsNaN(holeDiameterMm) || double.IsInfinity(holeDiameterMm) || holeDiameterMm <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(holeDiameterMm));
            }

            object? bodyObject = null;
            object? facesObject = null;
            var cylinderCandidates = new List<OwnedCylinderCandidate>();
            var planeCandidates = new List<OwnedPlaneCandidate>();
            var topologyIncomplete = false;
            try
            {
                if (screwOccurrence.Subassembly)
                {
                    return ScrewGeometryResolution.CreateUnsupported(
                        L10n.T(
                            "The inserted hardware is a subassembly; automatic resolution only supports parts.",
                            "El hardware insertado es un subconjunto; la resolución automática solo admite piezas.",
                            "De ingevoegde hardware is een subsamenstelling; automatische bepaling ondersteunt alleen onderdelen.",
                            "Perkakasan yang dimasukkan ialah subpemasangan; penentuan automatik hanya menyokong bahagian."));
                }

                bodyObject = GetOwnedPartBody(screwOccurrence);
                var body = bodyObject as Body;
                if (body == null)
                {
                    return ScrewGeometryResolution.CreateUnsupported(
                        L10n.T(
                            "The occurrence does not expose a Body compatible with the loaded interop.",
                            "La occurrence no expone un Body compatible con la interop cargada.",
                            "De occurrence biedt geen Body die compatibel is met de geladen interop.",
                            "Occurrence tidak menyediakan Body yang serasi dengan interop yang dimuatkan."));
                }

                facesObject = body.Faces[FeatureTopologyQueryTypeConstants.igQueryAll];
                var faces = facesObject as Faces;
                if (faces == null)
                {
                    return ScrewGeometryResolution.CreateUnsupported(
                        L10n.T(
                            "The Body does not expose a Faces collection compatible with the loaded interop.",
                            "El Body no expone una colección Faces compatible con la interop cargada.",
                            "De Body biedt geen Faces-verzameling die compatibel is met de geladen interop.",
                            "Body tidak menyediakan koleksi Faces yang serasi dengan interop yang dimuatkan."));
                }

                for (var index = 1; index <= faces.Count; index++)
                {
                    object? faceObject = faces.Item(index);
                    var face = faceObject as Face;
                    if (face == null)
                    {
                        topologyIncomplete = true;
                        ComInterop.ReleaseOwned(ref faceObject);
                        continue;
                    }
                    faceObject = null;

                    object? geometry = null;
                    var retained = false;
                    try
                    {
                        geometry = face.Geometry;
                        if (geometry is Cylinder cylinder)
                        {
                            var descriptor = FaceGeometryReader.DescribeCylinder(index, face, cylinder);
                            if (descriptor != null)
                            {
                                cylinderCandidates.Add(new OwnedCylinderCandidate(face, descriptor));
                                retained = true;
                            }
                            else
                            {
                                topologyIncomplete = true;
                            }
                        }
                        else if (geometry is Plane plane)
                        {
                            var descriptor = FaceGeometryReader.DescribePlane(index, face, plane);
                            if (descriptor != null)
                            {
                                planeCandidates.Add(new OwnedPlaneCandidate(face, descriptor));
                                retained = true;
                            }
                            else
                            {
                                topologyIncomplete = true;
                            }
                        }
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref geometry);
                        if (!retained) ComInterop.ReleaseOwned(ref face);
                    }
                }

                var classification = _classifier.Classify(
                    holeDiameterMm,
                    cylinderCandidates.Select(candidate => candidate.Descriptor).ToList(),
                    planeCandidates.Select(candidate => candidate.Descriptor).ToList());
                if (classification.Status == FastenerGeometryStatus.Unsupported)
                {
                    return ScrewGeometryResolution.CreateUnsupported(
                        AppendTopologyWarning(classification.Message, topologyIncomplete));
                }
                if (classification.Status == FastenerGeometryStatus.Ambiguous)
                {
                    return ScrewGeometryResolution.CreateAmbiguous(
                        AppendTopologyWarning(classification.Message, topologyIncomplete));
                }
                if (topologyIncomplete)
                {
                    return ScrewGeometryResolution.CreateAmbiguous(
                        classification.Message +
                        L10n.T(
                            " The topology was incomplete and does not allow confirming the pair automatically.",
                            " La topología estaba incompleta y no permite confirmar automáticamente la pareja.",
                            " De topologie was onvolledig en laat niet toe het paar automatisch te bevestigen.",
                            " Topologi tidak lengkap dan tidak membenarkan pasangan itu disahkan secara automatik."));
                }

                var selectedCylinder = cylinderCandidates.Single(
                    candidate => candidate.Descriptor.SourceIndex == classification.CylinderSourceIndex);
                var selectedPlane = planeCandidates.Single(
                    candidate => candidate.Descriptor.SourceIndex == classification.PlaneSourceIndex);
                Face? selectedAxisFace = null;
                Face? selectedSupportFace = null;
                try
                {
                    selectedAxisFace = selectedCylinder.TakeFace();
                    selectedSupportFace = selectedPlane.TakeFace();
                    var result = ScrewGeometryResolution.CreateResolved(
                        selectedAxisFace,
                        selectedSupportFace,
                        selectedPlane.Descriptor.OutwardNormal,
                        classification.ShankDiameterMm);
                    selectedAxisFace = null;
                    selectedSupportFace = null;
                    return result;
                }
                finally
                {
                    ComInterop.ReleaseOwned(ref selectedSupportFace);
                    ComInterop.ReleaseOwned(ref selectedAxisFace);
                }
            }
            finally
            {
                foreach (var candidate in planeCandidates) candidate.Dispose();
                foreach (var candidate in cylinderCandidates) candidate.Dispose();
                ComInterop.ReleaseOwned(ref facesObject);
                ComInterop.ReleaseOwned(ref bodyObject);
            }
        }

        /// <summary>
        /// Devuelve el cuerpo de diseño de la pieza de la occurrence. <c>Occurrence.Body</c>
        /// devuelve E_FAIL en Solid Edge 2026; la vía estable es el modelo del documento de la
        /// occurrence. Las caras quedan en coordenadas de pieza y se referencian con
        /// <c>AssemblyDocument.CreateReference(occurrence, face)</c>.
        /// </summary>
        internal static object? GetOwnedPartBody(Occurrence occurrence)
        {
            object? document = null;
            object? models = null;
            object? model = null;
            try
            {
                document = occurrence.OccurrenceDocument;
                models = document switch
                {
                    SolidEdgePart.PartDocument part => part.Models,
                    SolidEdgePart.SheetMetalDocument sheetMetal => sheetMetal.Models,
                    _ => null,
                };
                if (!(models is SolidEdgePart.Models typedModels) || typedModels.Count < 1) return null;

                model = typedModels.Item(1);
                return (model as SolidEdgePart.Model)?.Body;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref model);
                ComInterop.ReleaseOwned(ref models);
                ComInterop.ReleaseOwned(ref document);
            }
        }

        private static string AppendTopologyWarning(string message, bool topologyIncomplete) =>
            topologyIncomplete
                ? message + L10n.T(
                    " Part of the topology could not be described reliably.",
                    " Parte de la topología no pudo describirse con seguridad.",
                    " Een deel van de topologie kon niet betrouwbaar worden beschreven.",
                    " Sebahagian topologi tidak dapat diterangkan dengan pasti.")
                : message;

        private sealed class OwnedCylinderCandidate : IDisposable
        {
            private Face? _face;

            public OwnedCylinderCandidate(Face face, CylinderFaceDescriptor descriptor)
            {
                _face = face;
                Descriptor = descriptor;
            }

            public CylinderFaceDescriptor Descriptor { get; }

            public Face TakeFace()
            {
                var face = _face ?? throw new InvalidOperationException(L10n.T(
                    "The cylindrical face was already transferred.",
                    "La cara cilíndrica ya fue transferida.",
                    "Het cilindrische vlak is al overgedragen.",
                    "Muka silinder sudah dipindahkan."));
                _face = null;
                return face;
            }

            public void Dispose()
            {
                ComInterop.ReleaseOwned(ref _face);
            }
        }

        private sealed class OwnedPlaneCandidate : IDisposable
        {
            private Face? _face;

            public OwnedPlaneCandidate(Face face, PlaneFaceDescriptor descriptor)
            {
                _face = face;
                Descriptor = descriptor;
            }

            public PlaneFaceDescriptor Descriptor { get; }

            public Face TakeFace()
            {
                var face = _face ?? throw new InvalidOperationException(L10n.T(
                    "The flat face was already transferred.",
                    "La cara plana ya fue transferida.",
                    "Het vlakke oppervlak is al overgedragen.",
                    "Muka rata sudah dipindahkan."));
                _face = null;
                return face;
            }

            public void Dispose()
            {
                ComInterop.ReleaseOwned(ref _face);
            }
        }
    }
}
