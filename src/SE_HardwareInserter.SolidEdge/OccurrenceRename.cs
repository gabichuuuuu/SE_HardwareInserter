using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Library;
using SE_HardwareInserter.Core.Localization;
using SolidEdgeAssembly;
using SolidEdgeFramework;
using Path = System.IO.Path;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>Resultado de renombrar el hardware seleccionado.</summary>
    public sealed class RenameResult
    {
        internal RenameResult(
            int renamed,
            int skipped,
            string oldFileName,
            string newFileName,
            int stillOld,
            int unsolvedRelations,
            int lostRelations)
        {
            Renamed = renamed;
            Skipped = skipped;
            OldFileName = oldFileName;
            NewFileName = newFileName;
            StillOld = stillOld;
            UnsolvedRelations = unsolvedRelations;
            LostRelations = lostRelations;
        }

        /// <summary>Piezas del ensamblaje activo que ahora usan el archivo nuevo.</summary>
        public int Renamed { get; }

        /// <summary>Elementos seleccionados que no son piezas directas del ensamblaje activo.</summary>
        public int Skipped { get; }

        /// <summary>Nombre del archivo anterior, que se conserva en la carpeta Hardware.</summary>
        public string OldFileName { get; }

        /// <summary>Nombre del archivo nuevo.</summary>
        public string NewFileName { get; }

        /// <summary>Piezas directas que siguen usando el archivo anterior tras el cambio.</summary>
        public int StillOld { get; }

        /// <summary>Relaciones de las piezas cambiadas que quedaron sin resolver.</summary>
        public int UnsolvedRelations { get; }

        /// <summary>Relaciones que había antes del cambio y ya no están.</summary>
        public int LostRelations { get; }
    }

    /// <summary>
    /// «Renombra» el hardware seleccionado en el ensamblaje activo: Solid Edge guarda una copia
    /// idéntica de la pieza con el nombre nuevo en la carpeta Hardware (<c>SaveCopyAs</c>, que no
    /// choca con el bloqueo del archivo abierto) y todas las piezas directas del ensamblaje que
    /// usaban el archivo anterior pasan a la copia (<c>Occurrence.Replace</c> con «todas las
    /// iguales»). La geometría es la misma, así que las relaciones se conservan; se comprueban antes
    /// y después. El archivo anterior no se borra: otros ensamblajes pueden usarlo.
    /// </summary>
    public static class OccurrenceRename
    {
        /// <summary>Renombra el archivo de las piezas seleccionadas a <paramref name="requestedName"/>.</summary>
        public static RenameResult RenameSelected(
            Application application,
            string requestedName,
            IAppLogger logger,
            string operationId)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (logger == null) throw new ArgumentNullException(nameof(logger));

            AssemblyDocument? assembly = null;
            SelectSet? selectSet = null;
            Occurrence? first = null;
            var skipped = 0;
            string? oldPath = null;
            try
            {
                assembly = SolidEdgeHelper.GetActiveAssemblyOwned(application);
                selectSet = assembly.SelectSet;
                for (var index = 1; index <= selectSet.Count; index++)
                {
                    object? item = selectSet.Item(index);
                    try
                    {
                        if (!(item is Occurrence occurrence) || !OccurrenceReplacement.IsDirectChild(occurrence, assembly))
                        {
                            skipped++;
                            continue;
                        }

                        var path = FullPathOrEmpty(occurrence.OccurrenceFileName);
                        if (oldPath == null)
                        {
                            oldPath = path;
                            first = occurrence;
                            item = null;
                        }
                        else if (!string.Equals(oldPath, path, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                L10n.T(
                                    "Select only parts of the same file: the file is renamed, not each part.",
                                    "Seleccione solo piezas de un mismo archivo: se renombra el archivo, no cada pieza.",
                                    "Selecteer alleen onderdelen van hetzelfde bestand: het bestand wordt hernoemd, niet elk onderdeel.",
                                    "Pilih hanya bahagian daripada fail yang sama: fail yang dinamakan semula, bukan setiap bahagian."));
                        }
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref item);
                    }
                }

                if (first == null || oldPath == null)
                {
                    return new RenameResult(0, skipped, string.Empty, string.Empty, 0, 0, 0);
                }

                var newPath = HardwareRename.PlanTarget(assembly.Path, oldPath, requestedName);
                var before = SumRelations(assembly, oldPath, out var oldCount, out _);

                try
                {
                    SaveCopy(first, newPath);
                }
                catch (COMException ex)
                {
                    throw new IOException(
                        L10n.T(
                            $"Solid Edge could not save “{Path.GetFileName(newPath)}” in the Hardware folder: {ex.Message}" +
                            " If Windows does not allow writing to that folder, work with a copy of the assembly in another one where you can write.",
                            $"Solid Edge no pudo guardar «{Path.GetFileName(newPath)}» en la carpeta Hardware: {ex.Message}" +
                            " Si Windows no deja escribir en esa carpeta, trabaje con una copia del ensamblaje en otra donde pueda escribir.",
                            $"Solid Edge kon „{Path.GetFileName(newPath)}” niet opslaan in de map Hardware: {ex.Message}" +
                            " Als Windows niet toestaat dat er in die map wordt geschreven, werk dan met een kopie van de samenstelling in een andere map waarin u kunt schrijven.",
                            $"Solid Edge tidak dapat menyimpan “{Path.GetFileName(newPath)}” dalam folder Hardware: {ex.Message}" +
                            " Jika Windows tidak membenarkan penulisan dalam folder itu, gunakan salinan pemasangan dalam folder lain yang anda boleh tulis."),
                        ex);
                }
                if (!File.Exists(newPath))
                {
                    throw new IOException(L10n.T(
                        $"Solid Edge did not create “{Path.GetFileName(newPath)}”.",
                        $"Solid Edge no creó «{Path.GetFileName(newPath)}».",
                        $"Solid Edge heeft „{Path.GetFileName(newPath)}” niet gemaakt.",
                        $"Solid Edge tidak mencipta “{Path.GetFileName(newPath)}”."));
                }

                try
                {
                    first.Replace(newPath, true, Type.Missing);
                }
                catch (Exception ex)
                {
                    // Nadie apunta todavía a la copia: se retira para no dejar un archivo huérfano.
                    TryDelete(newPath, logger, operationId);
                    throw new InvalidOperationException(L10n.T(
                        "Solid Edge rejected the switch to the new file: ",
                        "Solid Edge rechazó el cambio al archivo nuevo: ",
                        "Solid Edge weigerde over te schakelen naar het nieuwe bestand: ",
                        "Solid Edge menolak pertukaran kepada fail baharu: ") + ex.Message, ex);
                }

                var after = SumRelations(assembly, newPath, out var newCount, out var unsolved);
                SumRelations(assembly, oldPath, out var stillOld, out _);
                var result = new RenameResult(
                    newCount,
                    skipped,
                    Path.GetFileName(oldPath),
                    Path.GetFileName(newPath),
                    stillOld,
                    unsolved,
                    Math.Max(0, before - after));

                logger.Info(
                    operationId,
                    "rename",
                    "Hardware renombrado.",
                    context: new Dictionary<string, string>
                    {
                        ["oldFile"] = result.OldFileName,
                        ["newFile"] = result.NewFileName,
                        ["occurrencesBefore"] = oldCount.ToString(),
                        ["occurrencesAfter"] = newCount.ToString(),
                        ["stillOld"] = stillOld.ToString(),
                        ["relationsBefore"] = before.ToString(),
                        ["relationsAfter"] = after.ToString(),
                        ["unsolved"] = unsolved.ToString(),
                    });
                return result;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref first);
                ComInterop.ReleaseOwned(ref selectSet);
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        private static void SaveCopy(Occurrence occurrence, string newPath)
        {
            object? document = null;
            try
            {
                document = occurrence.OccurrenceDocument;
                switch (document)
                {
                    case SolidEdgePart.PartDocument part:
                        part.SaveCopyAs(newPath);
                        break;
                    case SolidEdgePart.SheetMetalDocument sheetMetal:
                        sheetMetal.SaveCopyAs(newPath);
                        break;
                    default:
                        throw new InvalidOperationException(L10n.T(
                            "Only parts (.par) are renamed; the selection is another type of document.",
                            "Solo se renombran piezas (.par); la selección es otro tipo de documento.",
                            "Alleen onderdelen (.par) worden hernoemd; de selectie is een ander type document.",
                            "Hanya bahagian (.par) yang dinamakan semula; pilihan ialah jenis dokumen lain."));
                }
            }
            finally
            {
                ComInterop.ReleaseOwned(ref document);
            }
        }

        /// <summary>Suma las relaciones (sin Ground) de las piezas directas que usan <paramref name="filePath"/>.</summary>
        private static int SumRelations(AssemblyDocument assembly, string filePath, out int occurrenceCount, out int unsolved)
        {
            occurrenceCount = 0;
            unsolved = 0;
            var relations = 0;
            Occurrences? occurrences = null;
            object? item = null;
            try
            {
                occurrences = assembly.Occurrences;
                for (var index = 1; index <= occurrences.Count; index++)
                {
                    item = occurrences.Item(index);
                    if (item is Occurrence occurrence &&
                        string.Equals(FullPathOrEmpty(occurrence.OccurrenceFileName), filePath, StringComparison.OrdinalIgnoreCase))
                    {
                        occurrenceCount++;
                        relations += OccurrenceReplacement.CountRelations(occurrence, out var unsolvedHere);
                        unsolved += unsolvedHere;
                    }
                    ComInterop.ReleaseOwned(ref item);
                }
                return relations;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref item);
                ComInterop.ReleaseOwned(ref occurrences);
            }
        }

        private static string FullPathOrEmpty(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return path!;
            }
        }

        private static void TryDelete(string path, IAppLogger logger, string operationId)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                logger.Error(operationId, "rename", "No se pudo retirar la copia tras el rechazo de Solid Edge.", ex);
            }
        }
    }
}
