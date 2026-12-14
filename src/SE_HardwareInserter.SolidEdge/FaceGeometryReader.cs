using System;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Geometry;
using SolidEdgeAssembly;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Convierte caras COM en descriptores administrados, en milímetros y en coordenadas de la
    /// pieza. La extensión axial sale de las esquinas del rango paramétrico de la cara, y el
    /// sentido exterior de <c>Face.GetNormal</c>, que ya tiene en cuenta la orientación de la cara.
    /// </summary>
    internal static class FaceGeometryReader
    {
        private const double MetresToMillimetres = 1000.0;

        /// <summary>
        /// Describe una cara cilíndrica. Devuelve null si ni siquiera el eje o el radio son legibles;
        /// lo que no pueda medirse (extensión, concavidad) queda como desconocido.
        /// </summary>
        public static CylinderFaceDescriptor? DescribeCylinder(int sourceIndex, Face face, Cylinder cylinder)
        {
            Array basePoint = new double[3];
            Array axisVector = new double[3];
            cylinder.GetCylinderData(ref basePoint, ref axisVector, out var radius);
            if (!TryReadVector(axisVector, 1.0, out var axis) || axis.Length <= 1e-9) return null;

            var radiusMm = radius * MetresToMillimetres;
            if (!(radiusMm > 0) || double.IsInfinity(radiusMm)) return null;

            var unitAxis = axis.Normalize();
            if (!TryReadVector(basePoint, MetresToMillimetres, out var origin))
            {
                return new CylinderFaceDescriptor(sourceIndex, radiusMm, unitAxis, null, null, null, null);
            }

            double? extentStart = null;
            double? extentEnd = null;
            bool? isOuter = null;
            if (TryReadParamBox(face, out var box))
            {
                var minimum = double.MaxValue;
                var maximum = double.MinValue;
                var complete = true;
                foreach (var u in new[] { box.MinimumU, box.MaximumU })
                {
                    foreach (var v in new[] { box.MinimumV, box.MaximumV })
                    {
                        if (!TryReadPoint(face, u, v, out var corner))
                        {
                            complete = false;
                            continue;
                        }
                        var position = GeometryVector3.Dot(GeometryVector3.Subtract(corner, origin), unitAxis);
                        minimum = Math.Min(minimum, position);
                        maximum = Math.Max(maximum, position);
                    }
                }
                if (complete)
                {
                    extentStart = minimum;
                    extentEnd = maximum;
                }

                if (TryReadPoint(face, box.MiddleU, box.MiddleV, out var middle) &&
                    TryReadNormal(face, box.MiddleU, box.MiddleV, out var normal))
                {
                    var delta = GeometryVector3.Subtract(middle, origin);
                    var radial = GeometryVector3.Along(delta, unitAxis, -GeometryVector3.Dot(delta, unitAxis));
                    if (radial.Length > 1e-6)
                    {
                        // En un vástago la normal exterior se aleja del eje; en un agujero apunta hacia él.
                        isOuter = GeometryVector3.Dot(normal, radial) > 0;
                    }
                }
            }

            return new CylinderFaceDescriptor(
                sourceIndex,
                radiusMm,
                unitAxis,
                origin,
                extentStart,
                extentEnd,
                isOuter,
                TryReadThreadDiameterMm(face));
        }

        /// <summary>
        /// Diámetro nominal de la rosca de la operación que creó la cara (agujero roscado o rosca
        /// cosmética), o null si no tiene. Se lee de <c>HoleData.ThreadExternalDiameter</c>, en metros.
        /// </summary>
        public static double? TryReadThreadDiameterMm(Face face)
        {
            object? parent = null;
            object? holeData = null;
            try
            {
                parent = face.Parent;
                if (parent == null || parent is Body) return null;
                holeData = parent.GetType().InvokeMember(
                    "HoleData", System.Reflection.BindingFlags.GetProperty, null, parent, null);
                if (holeData == null) return null;
                var description = Convert.ToString(holeData.GetType().InvokeMember(
                    "ThreadDescription", System.Reflection.BindingFlags.GetProperty, null, holeData, null),
                    System.Globalization.CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(description)) return null;
                var external = Convert.ToDouble(holeData.GetType().InvokeMember(
                    "ThreadExternalDiameter", System.Reflection.BindingFlags.GetProperty, null, holeData, null),
                    System.Globalization.CultureInfo.InvariantCulture) * MetresToMillimetres;
                return external > 0 && !double.IsInfinity(external) ? external : (double?)null;
            }
            catch (Exception ex) when (
                ex is COMException ||
                ex is System.Reflection.TargetInvocationException ||
                ex is MissingMemberException ||
                ex is InvalidCastException ||
                ex is FormatException)
            {
                return null;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref holeData);
                ComInterop.ReleaseOwned(ref parent);
            }
        }

        /// <summary>
        /// Describe una cara plana con su normal exterior. Devuelve null si no puede demostrarse
        /// hacia qué lado queda el material.
        /// </summary>
        public static PlaneFaceDescriptor? DescribePlane(int sourceIndex, Face face, Plane plane)
        {
            if (!TryReadParamBox(face, out var box) ||
                !TryReadNormal(face, box.MiddleU, box.MiddleV, out var normal) ||
                normal.Length <= 1e-9)
            {
                return null;
            }

            Array rootPoint = new double[3];
            Array normalVector = new double[3];
            plane.GetPlaneData(ref rootPoint, ref normalVector);
            GeometryVector3? point = TryReadVector(rootPoint, MetresToMillimetres, out var root)
                ? root
                : (GeometryVector3?)null;
            return new PlaneFaceDescriptor(sourceIndex, normal.Normalize(), point, TryReadLoopCount(face));
        }

        /// <summary>Lee la matriz 4×4 de una occurrence (16 valores, vectores fila, origen en metros).</summary>
        public static bool TryReadMatrix(Occurrence occurrence, out double[] matrix)
        {
            matrix = new double[16];
            try
            {
                Array values = new double[16];
                occurrence.GetMatrix(ref values);
                if (values == null || values.Rank != 1 || values.Length < 16) return false;

                var lowerBound = values.GetLowerBound(0);
                for (var index = 0; index < 16; index++)
                {
                    var value = Convert.ToDouble(values.GetValue(lowerBound + index));
                    if (double.IsNaN(value) || double.IsInfinity(value)) return false;
                    matrix[index] = value;
                }
                return true;
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is FormatException)
            {
                return false;
            }
        }

        /// <summary>Lleva una dirección de la pieza al ensamblaje.</summary>
        public static GeometryVector3 TransformDirection(double[] matrix, GeometryVector3 direction) =>
            new GeometryVector3(
                (direction.X * matrix[0]) + (direction.Y * matrix[4]) + (direction.Z * matrix[8]),
                (direction.X * matrix[1]) + (direction.Y * matrix[5]) + (direction.Z * matrix[9]),
                (direction.X * matrix[2]) + (direction.Y * matrix[6]) + (direction.Z * matrix[10]));

        /// <summary>Transforma un punto en mm de la pieza al ensamblaje con la matriz de la occurrence.</summary>
        public static GeometryVector3 TransformPoint(double[] matrix, GeometryVector3 point)
        {
            var direction = TransformDirection(matrix, point);
            return new GeometryVector3(
                direction.X + (matrix[12] * MetresToMillimetres),
                direction.Y + (matrix[13] * MetresToMillimetres),
                direction.Z + (matrix[14] * MetresToMillimetres));
        }

        public static int? TryReadLoopCount(Face face)
        {
            object? loopsObject = null;
            try
            {
                loopsObject = face.Loops;
                return loopsObject is Loops loops ? loops.Count : (int?)null;
            }
            catch (COMException)
            {
                return null;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref loopsObject);
            }
        }

        public static bool TryReadVector(Array? values, double scale, out GeometryVector3 vector)
        {
            vector = default;
            if (values == null || values.Rank != 1 || values.Length < 3) return false;

            try
            {
                var lowerBound = values.GetLowerBound(0);
                vector = new GeometryVector3(
                    Convert.ToDouble(values.GetValue(lowerBound)) * scale,
                    Convert.ToDouble(values.GetValue(lowerBound + 1)) * scale,
                    Convert.ToDouble(values.GetValue(lowerBound + 2)) * scale);
                return vector.IsFinite;
            }
            catch (Exception ex) when (
                ex is InvalidCastException ||
                ex is FormatException ||
                ex is OverflowException ||
                ex is ArgumentException)
            {
                return false;
            }
        }

        private static bool TryReadParamBox(Face face, out ParamBox box)
        {
            box = default;
            try
            {
                Array minimum = new double[2];
                Array maximum = new double[2];
                face.GetParamRange(ref minimum, ref maximum);
                if (minimum == null || maximum == null || minimum.Length < 2 || maximum.Length < 2) return false;

                box = new ParamBox(
                    ReadDouble(minimum, 0),
                    ReadDouble(maximum, 0),
                    ReadDouble(minimum, 1),
                    ReadDouble(maximum, 1));
                return box.IsFinite;
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is FormatException)
            {
                return false;
            }
        }

        private static bool TryReadPoint(Face face, double u, double v, out GeometryVector3 point)
        {
            point = default;
            try
            {
                Array parameters = new[] { u, v };
                Array points = new double[3];
                face.GetPointAtParam(1, ref parameters, ref points);
                return TryReadVector(points, MetresToMillimetres, out point);
            }
            catch (COMException)
            {
                return false;
            }
        }

        private static bool TryReadNormal(Face face, double u, double v, out GeometryVector3 normal)
        {
            normal = default;
            try
            {
                Array parameters = new[] { u, v };
                Array normals = new double[3];
                face.GetNormal(1, ref parameters, ref normals);
                return TryReadVector(normals, 1.0, out normal);
            }
            catch (COMException)
            {
                return false;
            }
        }

        private static double ReadDouble(Array values, int offset) =>
            Convert.ToDouble(values.GetValue(values.GetLowerBound(0) + offset));

        private readonly struct ParamBox
        {
            public ParamBox(double minimumU, double maximumU, double minimumV, double maximumV)
            {
                MinimumU = minimumU;
                MaximumU = maximumU;
                MinimumV = minimumV;
                MaximumV = maximumV;
            }

            public double MinimumU { get; }

            public double MaximumU { get; }

            public double MinimumV { get; }

            public double MaximumV { get; }

            public double MiddleU => MinimumU + ((MaximumU - MinimumU) / 2.0);

            public double MiddleV => MinimumV + ((MaximumV - MinimumV) / 2.0);

            public bool IsFinite =>
                !double.IsNaN(MinimumU) && !double.IsInfinity(MinimumU) &&
                !double.IsNaN(MaximumU) && !double.IsInfinity(MaximumU) &&
                !double.IsNaN(MinimumV) && !double.IsInfinity(MinimumV) &&
                !double.IsNaN(MaximumV) && !double.IsInfinity(MaximumV);
        }
    }
}
