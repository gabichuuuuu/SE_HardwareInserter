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
    /// Caras de una tuerca o arandela recién insertada: el taladro que abraza el vástago y la cara
    /// plana de un extremo que apoya en el asiento. Con dos extremos planos se apoya la de mayor
    /// área (la valona de una tuerca con brida); en una arandela o tuerca simétrica da igual.
    /// </summary>
    public sealed class RingGeometryResolver : IScrewGeometryResolver
    {
        private const double MinimumBoreRatio = 0.8;
        private const double MaximumBoreRatio = 1.25;
        private const double SizeToleranceMm = 0.05;

        public ScrewGeometryResolution Resolve(Occurrence screwOccurrence, double holeDiameterMm)
        {
            if (screwOccurrence == null) throw new ArgumentNullException(nameof(screwOccurrence));
            if (double.IsNaN(holeDiameterMm) || double.IsInfinity(holeDiameterMm) || holeDiameterMm <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(holeDiameterMm));
            }
            if (!FaceGeometryReader.TryReadMatrix(screwOccurrence, out var matrix))
            {
                return Unsupported();
            }

            List<DetectedHole>? bores = null;
            try
            {
                bores = HoleScanner.Scan(screwOccurrence, onlyFaceIds: null, assemblyFullName: "ring");
                var fitting = bores
                    .Where(bore => bore.FitDiameterMm >= (holeDiameterMm * MinimumBoreRatio) - SizeToleranceMm
                        && bore.FitDiameterMm <= (holeDiameterMm * MaximumBoreRatio) + SizeToleranceMm
                        && bore.CanBeConstrained)
                    .ToList();
                if (fitting.Count == 0) return Unsupported();
                if (fitting.Count > 1)
                {
                    return ScrewGeometryResolution.CreateAmbiguous(L10n.T(
                        "The nut or washer has several bores that fit the shaft.",
                        "La tuerca o arandela tiene varios taladros que encajan en el vástago.",
                        "De moer of sluitring heeft meerdere boringen die op de schacht passen.",
                        "Nat atau sesendal mempunyai beberapa lubang yang muat pada batang."));
                }

                var bore = fitting[0];
                var end = ChooseEnd(bore);
                var seatFace = bore.GetSupportFace(end)!;
                var seatNormal = ToPart(matrix, bore.GetSupportOutwardNormal(end));
                return ScrewGeometryResolution.CreateResolved(
                    ComInterop.Duplicate(bore.AxisFace),
                    ComInterop.Duplicate(seatFace),
                    seatNormal,
                    bore.FitDiameterMm);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is InvalidCastException)
            {
                return Unsupported();
            }
            finally
            {
                if (bores != null)
                {
                    foreach (var bore in bores) bore.Dispose();
                }
            }
        }

        private static HoleEnd ChooseEnd(DetectedHole bore)
        {
            if (!bore.HasSupportAtMaximum) return HoleEnd.Minimum;
            if (!bore.HasSupportAtMinimum) return HoleEnd.Maximum;
            return Area(bore.GetSupportFace(HoleEnd.Maximum)!) > Area(bore.GetSupportFace(HoleEnd.Minimum)!) + 1e-9
                ? HoleEnd.Maximum
                : HoleEnd.Minimum;
        }

        private static double Area(Face face)
        {
            try
            {
                return face.Area;
            }
            catch (COMException)
            {
                return 0;
            }
        }

        // La matriz de la occurrence es de vectores fila: sus filas son los ejes de la pieza en el
        // ensamblaje, así que la inversa de la rotación es proyectar sobre ellas.
        private static GeometryVector3 ToPart(double[] matrix, GeometryVector3 direction) =>
            new GeometryVector3(
                (direction.X * matrix[0]) + (direction.Y * matrix[1]) + (direction.Z * matrix[2]),
                (direction.X * matrix[4]) + (direction.Y * matrix[5]) + (direction.Z * matrix[6]),
                (direction.X * matrix[8]) + (direction.Y * matrix[9]) + (direction.Z * matrix[10]));

        private static ScrewGeometryResolution Unsupported() =>
            ScrewGeometryResolution.CreateUnsupported(L10n.T(
                "The inserted part has no bore that fits the shaft with a flat face at its end.",
                "La pieza insertada no tiene un taladro que encaje en el vástago con una cara plana en su extremo.",
                "Het ingevoegde onderdeel heeft geen boring die op de schacht past met een vlak aan het uiteinde.",
                "Bahagian yang dimasukkan tidak mempunyai lubang yang muat pada batang dengan muka rata di hujungnya."));
    }
}
