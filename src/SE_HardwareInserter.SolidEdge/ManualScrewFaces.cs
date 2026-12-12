using System;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeFramework;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Caras del hardware elegidas a mano cuando la resolución automática no es concluyente: la
    /// cilíndrica del vástago y la plana de asiento. Pertenecen al archivo del hardware, por lo que
    /// valen para todas sus occurrences. Posee las dos caras.
    /// </summary>
    public sealed class ManualScrewFaces : IDisposable
    {
        private Face? _axisFace;
        private Face? _supportFace;

        private ManualScrewFaces(Face axisFace, Face supportFace, GeometryVector3? seatOutwardNormal)
        {
            _axisFace = axisFace;
            _supportFace = supportFace;
            SeatOutwardNormal = seatOutwardNormal;
        }

        internal Face AxisFace => _axisFace ?? throw new ObjectDisposedException(nameof(ManualScrewFaces));

        internal Face SupportFace => _supportFace ?? throw new ObjectDisposedException(nameof(ManualScrewFaces));

        /// <summary>Normal exterior del asiento en coordenadas de la pieza, si pudo leerse.</summary>
        public GeometryVector3? SeatOutwardNormal { get; }

        /// <summary>
        /// Comprueba que la referencia apunta a una cara cilíndrica del hardware provisional de la
        /// sesión. Lanza <see cref="InvalidOperationException"/> con el motivo si no lo es.
        /// </summary>
        public static void EnsureAxisCandidate(Reference reference, InsertionSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            session.ValidateReferenceBelongsToOccurrence(reference);
            Face? face = null;
            try
            {
                face = GeometryInterop.GetOwnedFace(reference);
                GeometryInterop.EnsureCylinder(face);
            }
            finally
            {
                ComInterop.ReleaseOwned(ref face);
            }
        }

        /// <summary>
        /// Crea la pareja a partir de dos referencias del hardware provisional: la primera a su
        /// cara cilíndrica y la segunda a su cara plana de asiento. Las referencias son prestadas.
        /// </summary>
        public static ManualScrewFaces FromReferences(
            Reference axisReference,
            Reference supportReference,
            InsertionSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            session.ValidateReferenceBelongsToOccurrence(axisReference);
            session.ValidateReferenceBelongsToOccurrence(supportReference);

            Face? axisFace = null;
            Face? supportFace = null;
            object? geometry = null;
            try
            {
                axisFace = GeometryInterop.GetOwnedFace(axisReference);
                GeometryInterop.EnsureCylinder(axisFace);
                supportFace = GeometryInterop.GetOwnedFace(supportReference);
                geometry = supportFace.Geometry;
                if (!(geometry is Plane plane))
                {
                    throw new InvalidOperationException(L10n.T(
                        "The second face must be the flat seat face.",
                        "La segunda cara debe ser la cara plana de asiento.",
                        "Het tweede vlak moet het vlakke zitvlak zijn.",
                        "Muka kedua mestilah muka dudukan yang rata."));
                }

                var normal = FaceGeometryReader.DescribePlane(0, supportFace, plane)?.OutwardNormal;
                var result = new ManualScrewFaces(axisFace, supportFace, normal);
                axisFace = null;
                supportFace = null;
                return result;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref geometry);
                ComInterop.ReleaseOwned(ref supportFace);
                ComInterop.ReleaseOwned(ref axisFace);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            ComInterop.ReleaseOwned(ref _supportFace);
            ComInterop.ReleaseOwned(ref _axisFace);
        }
    }

    /// <summary>
    /// Recoge en dos clics las caras del hardware provisional: primero la cilíndrica del vástago y
    /// después la plana de asiento. Conserva su propia referencia a la primera hasta completar.
    /// </summary>
    public sealed class GuidedFacePicker : IDisposable
    {
        private Reference? _axisReference;

        /// <summary>True cuando ya se eligió el vástago y falta la cara de asiento.</summary>
        public bool HasAxis => _axisReference != null;

        /// <summary>
        /// Recibe el objeto localizado por un clic (prestado). Devuelve null mientras falte la
        /// segunda cara y la pareja completa después. Lanza <see cref="InvalidOperationException"/>
        /// con el motivo si la cara no sirve; en ese caso se conserva lo ya elegido.
        /// </summary>
        public ManualScrewFaces? Offer(object located, InsertionSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (!(located is Reference reference))
            {
                throw new InvalidOperationException(L10n.T(
                    "Click a face of the hardware just inserted.",
                    "Haga clic sobre una cara del hardware recién insertado.",
                    "Klik op een vlak van de zojuist ingevoegde hardware.",
                    "Klik pada muka perkakasan yang baru dimasukkan."));
            }

            if (_axisReference == null)
            {
                ManualScrewFaces.EnsureAxisCandidate(reference, session);
                _axisReference = ComInterop.Duplicate(reference);
                return null;
            }

            var faces = ManualScrewFaces.FromReferences(_axisReference, reference, session);
            ComInterop.ReleaseOwned(ref _axisReference);
            return faces;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            ComInterop.ReleaseOwned(ref _axisReference);
        }
    }
}
