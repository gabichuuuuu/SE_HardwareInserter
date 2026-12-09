using System;
using System.Collections.Generic;
using System.Reflection;
using SE_HardwareInserter.Core.Diagnostics;
using SolidEdgeAssembly;
using SolidEdgeFramework;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>Resultado de reemplazar el hardware seleccionado.</summary>
    public sealed class ReplacementResult
    {
        internal ReplacementResult(int replaced, int skipped, int failed, int unsolvedRelations, int lostRelations)
        {
            Replaced = replaced;
            Skipped = skipped;
            Failed = failed;
            UnsolvedRelations = unsolvedRelations;
            LostRelations = lostRelations;
        }

        /// <summary>Piezas cuyo archivo se cambió.</summary>
        public int Replaced { get; }

        /// <summary>Elementos seleccionados que no son piezas directas del ensamblaje activo.</summary>
        public int Skipped { get; }

        /// <summary>Piezas en las que Solid Edge rechazó el reemplazo.</summary>
        public int Failed { get; }

        /// <summary>Relaciones de las piezas reemplazadas que quedaron sin resolver.</summary>
        public int UnsolvedRelations { get; }

        /// <summary>Relaciones que había antes del reemplazo y ya no están.</summary>
        public int LostRelations { get; }
    }

    /// <summary>
    /// Reemplaza el archivo de las piezas seleccionadas en el ensamblaje activo
    /// (<c>Occurrence.Replace</c>, sin «todas las iguales»), conservando su posición y relaciones
    /// en lo que Solid Edge pueda, y comprueba después el estado de esas relaciones.
    /// </summary>
    public static class OccurrenceReplacement
    {
        /// <summary>Reemplaza por <paramref name="localParPath"/> cada pieza directa seleccionada.</summary>
        public static ReplacementResult ReplaceSelected(
            Application application,
            string localParPath,
            IAppLogger logger,
            string operationId)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (string.IsNullOrWhiteSpace(localParPath)) throw new ArgumentException("Ruta vacía.", nameof(localParPath));
            if (logger == null) throw new ArgumentNullException(nameof(logger));

            AssemblyDocument? assembly = null;
            SelectSet? selectSet = null;
            var targets = new List<Occurrence>();
            var skipped = 0;
            try
            {
                assembly = SolidEdgeHelper.GetActiveAssemblyOwned(application);
                selectSet = assembly.SelectSet;
                for (var index = 1; index <= selectSet.Count; index++)
                {
                    object? item = selectSet.Item(index);
                    if (item is Occurrence occurrence && IsDirectChild(occurrence, assembly))
                    {
                        targets.Add(occurrence);
                        item = null;
                    }
                    else
                    {
                        skipped++;
                    }
                    ComInterop.ReleaseOwned(ref item);
                }

                if (targets.Count == 0)
                {
                    return new ReplacementResult(0, skipped, 0, 0, 0);
                }

                var replaced = 0;
                var failed = 0;
                var unsolved = 0;
                var lost = 0;
                foreach (var occurrence in targets)
                {
                    var previousFile = SafeFileName(occurrence);
                    var before = CountRelations(occurrence, out _);
                    try
                    {
                        occurrence.Replace(localParPath, false, Type.Missing);
                        replaced++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        logger.Error(operationId, "replace", "Solid Edge rechazó el reemplazo de una pieza.", ex);
                        continue;
                    }

                    // Tras Replace se vuelve a leer la misma occurrence; si ya no responde, no se
                    // puede comprobar y se informa como relaciones perdidas.
                    try
                    {
                        var after = CountRelations(occurrence, out var unsolvedHere);
                        unsolved += unsolvedHere;
                        lost += Math.Max(0, before - after);
                    }
                    catch (Exception ex)
                    {
                        lost += before;
                        logger.Error(operationId, "replace", "No se pudieron releer las relaciones tras el reemplazo.", ex);
                    }

                    logger.Info(
                        operationId,
                        "replace",
                        "Pieza reemplazada.",
                        context: new Dictionary<string, string>
                        {
                            ["previousFile"] = previousFile,
                            ["relationsBefore"] = before.ToString(),
                        });
                }

                return new ReplacementResult(replaced, skipped, failed, unsolved, lost);
            }
            finally
            {
                for (var index = 0; index < targets.Count; index++)
                {
                    var owned = targets[index];
                    ComInterop.ReleaseOwned(ref owned);
                }
                ComInterop.ReleaseOwned(ref selectSet);
                ComInterop.ReleaseOwned(ref assembly);
            }
        }

        internal static bool IsDirectChild(Occurrence occurrence, AssemblyDocument assembly)
        {
            object? parent = null;
            try
            {
                parent = occurrence.Parent;
                // El padre de una pieza directa es la colección Occurrences del propio ensamblaje.
                if (parent is Occurrences occurrences)
                {
                    object? owner = null;
                    try
                    {
                        owner = occurrences.Parent;
                        return ReferenceEquals(owner, assembly) ||
                               (owner is AssemblyDocument ownerAssembly &&
                                string.Equals(ownerAssembly.FullName, assembly.FullName, StringComparison.OrdinalIgnoreCase));
                    }
                    finally
                    {
                        ComInterop.ReleaseOwned(ref owner);
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref parent);
            }
        }

        private static string SafeFileName(Occurrence occurrence)
        {
            try
            {
                return System.IO.Path.GetFileName(occurrence.OccurrenceFileName) ?? string.Empty;
            }
            catch (Exception)
            {
                return "unavailable";
            }
        }

        /// <summary>Cuenta las relaciones de la pieza (sin la de Ground) y cuántas no están resueltas.</summary>
        internal static int CountRelations(Occurrence occurrence, out int unsolved)
        {
            unsolved = 0;
            object? relationsObject = null;
            object? relation = null;
            try
            {
                relationsObject = occurrence.Relations3d;
                if (!(relationsObject is Relations3d relations)) return 0;

                var count = 0;
                for (var index = 1; index <= relations.Count; index++)
                {
                    relation = relations.Item(index);
                    if (!(relation is GroundRelation3d))
                    {
                        count++;
                        if (!IsSolved(relation)) unsolved++;
                    }
                    ComInterop.ReleaseOwned(ref relation);
                }
                return count;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref relation);
                ComInterop.ReleaseOwned(ref relationsObject);
            }
        }

        private static bool IsSolved(object? relation)
        {
            if (relation == null) return false;
            try
            {
                // Cada tipo de relación expone Status por IDispatch; no comparten interfaz común.
                var status = relation.GetType().InvokeMember(
                    "Status",
                    BindingFlags.GetProperty,
                    binder: null,
                    target: relation,
                    args: null);
                return Convert.ToInt32(status) == (int)Relation3dStatusConstants.igRelation3dStatusSolved;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
