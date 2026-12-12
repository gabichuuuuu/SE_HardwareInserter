using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SE_HardwareInserter.Core.Localization;

namespace SE_HardwareInserter.Core.Library
{
    /// <summary>Copia local de un archivo de hardware dentro de la carpeta <c>Hardware</c> del ensamblaje.</summary>
    public sealed class LocalHardwareCopy
    {
        internal LocalHardwareCopy(string sha256, string sourceFullPath, string localPath)
        {
            Sha256 = sha256;
            SourceFullPath = sourceFullPath;
            LocalPath = localPath;
        }

        /// <summary>SHA-256 completo, en hexadecimal minúscula, de la copia local.</summary>
        public string Sha256 { get; }

        /// <summary>Ruta absoluta del archivo maestro de la librería.</summary>
        public string SourceFullPath { get; }

        /// <summary>Ruta absoluta de la copia que se inserta en Solid Edge.</summary>
        public string LocalPath { get; }
    }

    /// <summary>
    /// Copia el hardware a una única carpeta <c>Hardware</c> junto al ensamblaje, sin subcarpetas
    /// ni archivos auxiliares. Un archivo ya presente con el mismo contenido se reutiliza; nunca se
    /// sobrescribe uno distinto, porque las piezas ya colocadas apuntan a él: en ese caso la copia
    /// recibe un sufijo (<c>M8x30 (2).par</c>).
    /// </summary>
    public sealed class LocalHardwareCache
    {
        internal const string HardwareFolderName = "Hardware";
        private const string TempPrefix = ".copy-";
        private const string TempExtension = ".tmp";
        private const int MaxVariants = 999;

        /// <summary>Clave de <see cref="Exception.Data"/> con el paso de la copia que Windows denegó.</summary>
        internal const string StepDataKey = "copyStep";

        /// <summary>Paso denegado: crear la carpeta <c>Hardware</c>.</summary>
        internal const string CreateDirectoryStep = "create-directory";

        /// <summary>Paso denegado: escribir la copia dentro de <c>Hardware</c>.</summary>
        internal const string WriteCopyStep = "write-copy";

        private static string CreateDeniedMessage => L10n.T(
            "Windows did not allow creating the Hardware folder next to the assembly, where the add-in copies the hardware. " +
            "Create it by hand in File Explorer and try again; if you cannot either, work with a copy " +
            "of the assembly in a folder where you can write.",
            "Windows no dejó crear la carpeta Hardware junto al ensamblaje, donde el add-in copia el hardware. " +
            "Créela a mano desde el Explorador y vuelva a intentarlo; si tampoco puede, trabaje con una copia " +
            "del ensamblaje en una carpeta donde pueda escribir.",
            "Windows liet niet toe dat de map Hardware naast de samenstelling werd gemaakt, waar de invoegtoepassing de hardware naartoe kopieert. " +
            "Maak deze handmatig aan in Verkenner en probeer het opnieuw; lukt dat ook niet, werk dan met een kopie " +
            "van de samenstelling in een map waarin u kunt schrijven.",
            "Windows tidak membenarkan folder Hardware dicipta di sebelah pemasangan, tempat add-in menyalin perkakasan. " +
            "Ciptanya secara manual dalam File Explorer dan cuba lagi; jika itu juga tidak boleh, gunakan salinan " +
            "pemasangan dalam folder yang anda boleh tulis.");

        private static string WriteDeniedMessage => L10n.T(
            "Windows does not allow writing to the Hardware folder next to the assembly, where the add-in copies the hardware. " +
            "Work with a copy of the assembly in a folder where you can write.",
            "Windows no deja escribir en la carpeta Hardware junto al ensamblaje, donde el add-in copia el hardware. " +
            "Trabaje con una copia del ensamblaje en una carpeta donde pueda escribir.",
            "Windows staat niet toe dat er wordt geschreven in de map Hardware naast de samenstelling, waar de invoegtoepassing de hardware naartoe kopieert. " +
            "Werk met een kopie van de samenstelling in een map waarin u kunt schrijven.",
            "Windows tidak membenarkan penulisan dalam folder Hardware di sebelah pemasangan, tempat add-in menyalin perkakasan. " +
            "Gunakan salinan pemasangan dalam folder yang anda boleh tulis.");

        /// <summary>
        /// Devuelve una copia local verificada de <paramref name="source"/> en
        /// <c>&lt;ensamblaje&gt;\Hardware</c>. Seguro frente a otra instancia copiando a la vez.
        /// </summary>
        public LocalHardwareCopy EnsureLocalCopy(string assemblyDirectory, LibraryItem source)
        {
            return EnsureLocalCopy(assemblyDirectory, source, targetFileName: null);
        }

        /// <summary>
        /// Igual que <see cref="EnsureLocalCopy(string, LibraryItem)"/>, pero guarda la copia con el
        /// nombre elegido por el usuario (validado con <see cref="HardwareFileName.Normalize"/>). Un
        /// nombre explícito nunca recibe sufijo: si ya existe con otro contenido se lanza
        /// <see cref="IOException"/> para que el usuario elija otro.
        /// </summary>
        public LocalHardwareCopy EnsureLocalCopy(string assemblyDirectory, LibraryItem source, string? targetFileName)
        {
            if (string.IsNullOrWhiteSpace(assemblyDirectory))
            {
                throw new ArgumentException(
                    L10n.T("The assembly folder cannot be empty.", "El directorio del ensamblaje no puede estar vacío.", "De map van de samenstelling mag niet leeg zijn.", "Folder pemasangan tidak boleh kosong."),
                    nameof(assemblyDirectory));
            }
            if (source == null) throw new ArgumentNullException(nameof(source));

            var normalizedAssemblyDirectory = Path.GetFullPath(assemblyDirectory);
            if (!Directory.Exists(normalizedAssemblyDirectory))
            {
                throw new DirectoryNotFoundException(L10n.T(
                    $"The assembly folder '{assemblyDirectory}' does not exist.",
                    $"No existe el directorio del ensamblaje '{assemblyDirectory}'.",
                    $"De map van de samenstelling '{assemblyDirectory}' bestaat niet.",
                    $"Folder pemasangan '{assemblyDirectory}' tidak wujud."));
            }

            var sourcePath = Path.GetFullPath(source.FullPath);
            ValidateSource(source, sourcePath);
            var explicitName = string.IsNullOrWhiteSpace(targetFileName)
                ? null
                : HardwareFileName.Normalize(targetFileName!);
            var fullHash = ComputeSha256(sourcePath);

            var hardwareDirectory = Path.Combine(normalizedAssemblyDirectory, HardwareFolderName);
            try
            {
                Directory.CreateDirectory(hardwareDirectory);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw Denied(CreateDeniedMessage, CreateDirectoryStep, hardwareDirectory, normalizedAssemblyDirectory, ex);
            }
            CleanupStaleTemporaries(hardwareDirectory);

            var firstName = explicitName ?? source.Filename;
            var baseName = Path.GetFileNameWithoutExtension(firstName);
            var extension = Path.GetExtension(firstName);
            var maxVariants = explicitName == null ? MaxVariants : 1;
            for (var variant = 1; variant <= maxVariants; variant++)
            {
                var fileName = variant == 1 ? firstName : $"{baseName} ({variant}){extension}";
                var localPath = Path.Combine(hardwareDirectory, fileName);

                if (!File.Exists(localPath))
                {
                    bool created;
                    try
                    {
                        created = TryCreate(sourcePath, localPath, fullHash);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        throw Denied(WriteDeniedMessage, WriteCopyStep, hardwareDirectory, normalizedAssemblyDirectory, ex);
                    }
                    if (created)
                    {
                        return new LocalHardwareCopy(fullHash, sourcePath, localPath);
                    }
                    // Otra instancia creó el archivo entretanto: se compara como cualquier existente.
                }

                if (string.Equals(ComputeSha256(localPath), fullHash, StringComparison.OrdinalIgnoreCase))
                {
                    return new LocalHardwareCopy(fullHash, sourcePath, localPath);
                }
            }

            if (explicitName != null)
            {
                throw new IOException(L10n.T(
                    $"'{explicitName}' already exists in the Hardware folder with different content. Choose another name.",
                    $"Ya existe '{explicitName}' en la carpeta Hardware con otro contenido. Elija otro nombre.",
                    $"'{explicitName}' bestaat al in de map Hardware met een andere inhoud. Kies een andere naam.",
                    $"'{explicitName}' sudah wujud dalam folder Hardware dengan kandungan yang berbeza. Pilih nama lain."));
            }
            throw new IOException(L10n.T(
                $"There are too many different versions of '{source.Filename}' in '{hardwareDirectory}'.",
                $"Hay demasiadas versiones distintas de '{source.Filename}' en '{hardwareDirectory}'.",
                $"Er zijn te veel verschillende versies van '{source.Filename}' in '{hardwareDirectory}'.",
                $"Terlalu banyak versi berbeza bagi '{source.Filename}' dalam '{hardwareDirectory}'."));
        }

        /// <summary>
        /// Traduce el «Access to the path … is denied» de Windows: el panel lo muestra tal cual y no
        /// dice que el add-in necesita escribir junto al ensamblaje ni qué puede hacer el usuario. La ruta
        /// va al final: el panel puede cortar un mensaje largo y lo que hay que hacer debe verse antes.
        /// Crear la carpeta se distingue de escribir en ella: en una librería sincronizada se vio a
        /// Windows negar a Solid Edge la creación de <c>Hardware</c> mientras el Explorador sí podía
        /// crearla, y una vez creada a mano la copia funcionó. <see cref="Exception.Data"/> lleva el
        /// paso, si la carpeta existe y los atributos de la del ensamblaje, para el log.
        /// </summary>
        private static UnauthorizedAccessException Denied(
            string message,
            string step,
            string hardwareDirectory,
            string assemblyDirectory,
            UnauthorizedAccessException inner)
        {
            var exception = new UnauthorizedAccessException(
                message + L10n.T($" Folder: '{hardwareDirectory}'.", $" Carpeta: '{hardwareDirectory}'.", $" Map: '{hardwareDirectory}'.", $" Folder: '{hardwareDirectory}'."),
                inner);
            exception.Data[StepDataKey] = step;
            exception.Data["hardwareExists"] = Directory.Exists(hardwareDirectory) ? "true" : "false";
            exception.Data["assemblyFolderAttributes"] = DescribeAttributes(assemblyDirectory);
            return exception;
        }

        /// <summary>Atributos en hexadecimal: incluye los de archivos en la nube, que el enum no nombra.</summary>
        private static string DescribeAttributes(string path)
        {
            try
            {
                return "0x" + ((int)File.GetAttributes(path)).ToString("x", CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return "unavailable";
            }
        }

        private static void ValidateSource(LibraryItem source, string sourcePath)
        {
            var fileName = Path.GetFileName(sourcePath);
            if (!string.Equals(fileName, source.Filename, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    L10n.T(
                        "The item name does not match the path of the master file.",
                        "El nombre del elemento no coincide con la ruta del archivo maestro.",
                        "De naam van het item komt niet overeen met het pad van het hoofdbestand.",
                        "Nama item tidak sepadan dengan laluan fail induk."),
                    nameof(source));
            }
            if (!string.Equals(Path.GetExtension(fileName), ".par", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    L10n.T("Only .par files are supported.", "Solo se admiten archivos .par.", "Alleen .par-bestanden worden ondersteund.", "Hanya fail .par yang disokong."),
                    nameof(source));
            }
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    L10n.T(
                        "The hardware master file was not found.",
                        "No se encuentra el archivo maestro de hardware.",
                        "Het hoofdbestand van de hardware is niet gevonden.",
                        "Fail induk perkakasan tidak ditemui."),
                    sourcePath);
            }
        }

        /// <summary>
        /// Copia a un temporal, verifica el hash y lo renombra al destino. Devuelve false si el destino
        /// apareció mientras tanto; <see cref="File.Move(string, string)"/> nunca sobrescribe.
        /// </summary>
        private static bool TryCreate(string sourcePath, string localPath, string fullHash)
        {
            var directory = Path.GetDirectoryName(localPath)
                ?? throw new InvalidOperationException("La ruta local no tiene directorio.");
            var tempPath = Path.Combine(directory, TempPrefix + Guid.NewGuid().ToString("N") + TempExtension);
            try
            {
                CopyAndFlush(sourcePath, tempPath);
                if (!string.Equals(ComputeSha256(tempPath), fullHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(L10n.T(
                        "The master file changed while it was being copied; nothing was inserted.",
                        "El archivo maestro cambió mientras se copiaba; no se insertó nada.",
                        "Het hoofdbestand is gewijzigd tijdens het kopiëren; er is niets ingevoegd.",
                        "Fail induk berubah semasa disalin; tiada apa-apa yang dimasukkan."));
                }

                try
                {
                    File.Move(tempPath, localPath);
                    return true;
                }
                catch (IOException) when (File.Exists(localPath))
                {
                    return false;
                }
            }
            finally
            {
                DeleteIfExists(tempPath);
            }
        }

        private static void CleanupStaleTemporaries(string hardwareDirectory)
        {
            string[] candidates;
            try
            {
                candidates = Directory.GetFiles(
                    hardwareDirectory,
                    TempPrefix + "*" + TempExtension,
                    SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return;
            }

            foreach (var candidate in candidates)
            {
                try
                {
                    using (new FileStream(candidate, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        // La apertura exclusiva confirma que ninguna otra copia lo está escribiendo.
                    }
                    File.Delete(candidate);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Abierto por otra copia en curso: se limpia en un acceso posterior.
                }
            }
        }

        private static void CopyAndFlush(string sourcePath, string destinationPath)
        {
            using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(destination);
                destination.Flush(flushToDisk: true);
            }
        }

        private static string ComputeSha256(string filePath)
        {
            // Solid Edge puede tener abierta la copia local: se lee sin exigir acceso exclusivo.
            using (var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var sha256 = SHA256.Create())
            {
                var bytes = sha256.ComputeHash(stream);
                var builder = new StringBuilder(bytes.Length * 2);
                foreach (var value in bytes)
                {
                    builder.Append(value.ToString("x2"));
                }
                return builder.ToString();
            }
        }

        private static void DeleteIfExists(string filePath)
        {
            try
            {
                if (File.Exists(filePath)) File.Delete(filePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // La limpieza es best-effort y nunca debe ocultar el error original.
            }
        }
    }
}
