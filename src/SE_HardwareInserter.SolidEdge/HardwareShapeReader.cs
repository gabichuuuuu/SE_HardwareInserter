using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Geometry;
using SolidEdgeFramework;
using SolidEdgeGeometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Lee la forma de un archivo de la librería (tornillo, o tuerca o arandela) abriéndolo en
    /// Solid Edge sin ventana, para cerrarlo enseguida sin guardar. Un archivo que el usuario ya
    /// tiene abierto se lee sin cerrarlo. Debe llamarse en el hilo de Solid Edge.
    /// </summary>
    public static class HardwareShapeReader
    {
        // DocRelationAutoServer = 8: abre el documento en segundo plano, sin ventana.
        private const int OpenInBackground = 8;
        private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
        private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

        /// <summary>
        /// Devuelve la forma, o <see cref="HardwareShape.Unknown"/> (con el nominal recibido) si el
        /// archivo no puede leerse, solo está en la nube o no es inequívoco.
        /// </summary>
        public static HardwareShape Read(Application application, string path, double? nominalMm)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("La ruta no puede estar vacía.", nameof(path));

            var unknown = new HardwareShape(HardwareKind.Unknown, nominalMm);
            object? document = null;
            var opened = false;
            bool? previousAlerts = null;
            try
            {
                if (!File.Exists(path) || IsOnlineOnly(path)) return unknown;

                document = FindOpen(application, path);
                if (document == null)
                {
                    previousAlerts = application.DisplayAlerts;
                    application.DisplayAlerts = false;
                    document = application.Documents.Open(path, OpenInBackground);
                    opened = true;
                }
                if (!(document is SolidEdgePart.PartDocument part)) return unknown;

                var cylinders = ReadCylinders(part);
                var shape = HardwareShapeClassifier.Classify(cylinders, nominalMm);
                return shape.Kind == HardwareKind.Unknown ? unknown : shape;
            }
            catch (Exception ex) when (
                ex is COMException ||
                ex is IOException ||
                ex is UnauthorizedAccessException ||
                ex is InvalidCastException)
            {
                return unknown;
            }
            finally
            {
                if (opened && document != null)
                {
                    try
                    {
                        document.GetType().InvokeMember(
                            "Close", System.Reflection.BindingFlags.InvokeMethod, null, document, new object[] { false });
                    }
                    catch (Exception ex) when (ex is COMException || ex is System.Reflection.TargetInvocationException)
                    {
                        // Si no se cierra queda abierto sin ventana; no se guarda nada.
                    }
                }
                if (previousAlerts.HasValue)
                {
                    try
                    {
                        application.DisplayAlerts = previousAlerts.Value;
                    }
                    catch (COMException)
                    {
                        // Solid Edge no respondió; el valor anterior queda pendiente de restaurar por él.
                    }
                }
                ComInterop.ReleaseOwned(ref document);
            }
        }

        private static List<CylinderFaceDescriptor> ReadCylinders(SolidEdgePart.PartDocument part)
        {
            var result = new List<CylinderFaceDescriptor>();
            object? models = null;
            object? model = null;
            object? bodyObject = null;
            object? facesObject = null;
            try
            {
                models = part.Models;
                if (!(models is SolidEdgePart.Models modelCollection) || modelCollection.Count == 0) return result;
                model = modelCollection.Item(1);
                bodyObject = ((SolidEdgePart.Model)model).Body;
                if (!(bodyObject is Body body)) return result;
                facesObject = body.Faces[FeatureTopologyQueryTypeConstants.igQueryAll];
                if (!(facesObject is Faces faces)) return result;
                for (var index = 1; index <= faces.Count; index++)
                {
                    object? faceObject = faces.Item(index);
                    object? geometry = null;
                    try
                    {
                        if (!(faceObject is Face face)) continue;
                        geometry = face.Geometry;
                        if (!(geometry is Cylinder cylinder)) continue;
                        var descriptor = FaceGeometryReader.DescribeCylinder(index, face, cylinder);
                        if (descriptor != null) result.Add(descriptor);
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref geometry);
                        ComInterop.ReleaseOwned(ref faceObject);
                    }
                }
                return result;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref facesObject);
                ComInterop.ReleaseOwned(ref bodyObject);
                ComInterop.ReleaseOwned(ref model);
                ComInterop.ReleaseOwned(ref models);
            }
        }

        private static object? FindOpen(Application application, string path)
        {
            object? documents = null;
            try
            {
                documents = application.Documents;
                if (!(documents is Documents collection)) return null;
                for (var index = 1; index <= collection.Count; index++)
                {
                    object? item = collection.Item(index);
                    try
                    {
                        var fullName = Convert.ToString(item!.GetType().InvokeMember(
                            "FullName", System.Reflection.BindingFlags.GetProperty, null, item, null));
                        if (string.Equals(fullName, path, StringComparison.OrdinalIgnoreCase))
                        {
                            var found = item;
                            item = null;
                            return found;
                        }
                    }
                    catch (Exception ex) when (ex is COMException || ex is System.Reflection.TargetInvocationException)
                    {
                        // Un documento sin nombre legible no es el buscado.
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref item);
                    }
                }
                return null;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref documents);
            }
        }

        private static bool IsOnlineOnly(string path)
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;
        }
    }
}
