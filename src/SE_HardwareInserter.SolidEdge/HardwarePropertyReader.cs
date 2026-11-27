using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Geometry;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Lee el diámetro nominal de un archivo de hardware desde sus propiedades personalizadas, sin
    /// abrirlo en Solid Edge. Solo lectura; lo que no pueda leerse se trata como desconocido.
    /// </summary>
    public static class HardwarePropertyReader
    {
        private const string CustomPropertySetName = "Custom";
        private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
        private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

        /// <summary>
        /// Devuelve el diámetro en milímetros de la primera propiedad de <paramref name="propertyNames"/>
        /// que exista y contenga un número, o null. Un archivo que solo está en la nube no se lee,
        /// para no provocar su descarga.
        /// </summary>
        public static double? TryReadNominalDiameterMm(string path, IReadOnlyList<string> propertyNames)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("La ruta no puede estar vacía.", nameof(path));
            if (propertyNames == null) throw new ArgumentNullException(nameof(propertyNames));
            if (propertyNames.Count == 0) return null;

            SolidEdgeFileProperties.PropertySets? sets = null;
            var opened = false;
            try
            {
                if (IsOnlineOnly(path)) return null;

                sets = new SolidEdgeFileProperties.PropertySets();
                sets.Open(path, true);
                opened = true;

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var setIndex = 0; setIndex < sets.Count; setIndex++)
                {
                    object? setObject = sets[setIndex];
                    try
                    {
                        if (!(setObject is SolidEdgeFileProperties.Properties properties)) continue;
                        if (!string.Equals(properties.Name, CustomPropertySetName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        ReadProperties(properties, values);
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref setObject);
                    }
                }

                foreach (var name in propertyNames)
                {
                    if (values.TryGetValue(name, out var text))
                    {
                        var diameter = NominalDiameter.TryParse(text);
                        if (diameter.HasValue) return diameter;
                    }
                }
                return null;
            }
            catch (Exception ex) when (
                ex is COMException ||
                ex is IOException ||
                ex is UnauthorizedAccessException ||
                ex is InvalidCastException ||
                ex is ArgumentException ||
                ex is NotSupportedException)
            {
                return null;
            }
            finally
            {
                if (opened && sets != null)
                {
                    try
                    {
                        sets.Close();
                    }
                    catch (COMException)
                    {
                        // El archivo se abrió en solo lectura: no queda nada que proteger.
                    }
                }
                ComInterop.ReleaseOwned(ref sets);
            }
        }

        private static void ReadProperties(
            SolidEdgeFileProperties.Properties properties,
            IDictionary<string, string> values)
        {
            for (var index = 0; index < properties.Count; index++)
            {
                object? propertyObject = properties[index];
                try
                {
                    if (!(propertyObject is SolidEdgeFileProperties.Property property)) continue;
                    var name = property.Name;
                    if (string.IsNullOrWhiteSpace(name) || values.ContainsKey(name)) continue;
                    var text = Convert.ToString(property.Value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(text)) values[name] = text;
                }
                finally
                {
                    ComInterop.ReleaseOwned(ref propertyObject);
                }
            }
        }

        private static bool IsOnlineOnly(string path)
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;
        }
    }
}
