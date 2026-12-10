using System;
using System.IO;
using SE_HardwareInserter.Core.Localization;

namespace SE_HardwareInserter.Core.Library
{
    /// <summary>
    /// Regla para «renombrar» el hardware ya colocado. El archivo en uso no se puede renombrar
    /// (Solid Edge lo tiene abierto y el ensamblaje apunta a su nombre), así que se guarda una copia
    /// con el nombre nuevo junto a él y el ensamblaje pasa a usarla. El archivo anterior se conserva
    /// porque otros ensamblajes de la carpeta pueden seguir apuntando a él.
    /// </summary>
    public static class HardwareRename
    {
        /// <summary>
        /// Devuelve la ruta del archivo nuevo en la carpeta <c>Hardware</c> del ensamblaje. Lanza
        /// <see cref="ArgumentException"/> si el nombre no es válido,
        /// <see cref="InvalidOperationException"/> si la pieza no está en esa carpeta o ya tiene ese
        /// nombre, e <see cref="IOException"/> si el nombre ya existe; los mensajes son para el usuario.
        /// </summary>
        public static string PlanTarget(string assemblyDirectory, string currentFilePath, string requestedName)
        {
            if (string.IsNullOrWhiteSpace(assemblyDirectory))
            {
                throw new InvalidOperationException(L10n.T(
                    "Save the assembly before renaming hardware.",
                    "Guarde el ensamblaje antes de renombrar hardware."));
            }
            if (string.IsNullOrWhiteSpace(currentFilePath))
            {
                throw new InvalidOperationException(L10n.T(
                    "Solid Edge did not return the file of the selected part.",
                    "Solid Edge no devolvió el archivo de la pieza seleccionada."));
            }

            var newName = HardwareFileName.Normalize(requestedName);
            var hardwareDirectory = Path.Combine(Path.GetFullPath(assemblyDirectory), LocalHardwareCache.HardwareFolderName);
            var current = Path.GetFullPath(currentFilePath);
            var currentDirectory = Path.GetDirectoryName(current) ?? string.Empty;
            if (!string.Equals(
                    currentDirectory.TrimEnd(Path.DirectorySeparatorChar),
                    hardwareDirectory.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L10n.T(
                    $"Only hardware in the Hardware folder of this assembly is renamed; “{Path.GetFileName(current)}” is in another folder.",
                    $"Solo se renombra el hardware de la carpeta Hardware de este ensamblaje; «{Path.GetFileName(current)}» está en otra carpeta."));
            }

            var target = Path.Combine(hardwareDirectory, newName);
            // Windows no distingue mayúsculas: el mismo nombre con otras mayúsculas sería el mismo
            // archivo y la copia lo sobrescribiría.
            if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L10n.T(
                    $"The part is already named “{Path.GetFileName(current)}”.",
                    $"La pieza ya se llama «{Path.GetFileName(current)}»."));
            }
            if (File.Exists(target))
            {
                throw new IOException(L10n.T(
                    $"“{newName}” already exists in the Hardware folder. Choose another name.",
                    $"Ya existe «{newName}» en la carpeta Hardware. Elija otro nombre."));
            }
            return target;
        }
    }
}
