using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidEdgeAssembly;
using SolidEdgeFramework;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>
    /// Resalta en el ensamblaje las paredes de los agujeros detectados. Es una ayuda visual: si
    /// Solid Edge rechaza el resaltado, la detección sigue siendo válida.
    /// </summary>
    public sealed class HoleHighlighter : IDisposable
    {
        private readonly List<Reference> _references = new List<Reference>();
        private HighlightSet? _set;

        /// <summary>Sustituye el resaltado actual por el de los agujeros indicados.</summary>
        /// <returns>False si Solid Edge no aceptó el resaltado.</returns>
        public bool Show(Application application, IEnumerable<DetectedHole> holes)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (holes == null) throw new ArgumentNullException(nameof(holes));

            Clear();
            object? document = null;
            HighlightSets? sets = null;
            try
            {
                document = application.ActiveDocument;
                if (!(document is AssemblyDocument assembly)) return false;

                sets = assembly.HighlightSets;
                _set = sets.Add();
                foreach (var hole in holes)
                {
                    object? created = assembly.CreateReference(hole.Occurrence, hole.AxisFace);
                    if (created is Reference reference)
                    {
                        _references.Add(reference);
                        _set.AddItem(reference);
                    }
                    else
                    {
                        ComInterop.ReleaseOwned(ref created);
                    }
                }
                _set.Draw();
                return true;
            }
            catch (Exception ex) when (
                ex is COMException ||
                ex is InvalidCastException ||
                ex is ObjectDisposedException)
            {
                Clear();
                return false;
            }
            finally
            {
                ComInterop.ReleaseOwned(ref sets);
                ComInterop.ReleaseOwned(ref document);
            }
        }

        /// <summary>Quita el resaltado. Puede llamarse sin resaltado activo.</summary>
        public void Clear()
        {
            var set = _set;
            _set = null;
            if (set != null)
            {
                try
                {
                    set.RemoveAll();
                    set.Delete();
                }
                catch (Exception ex) when (ex is COMException || ex is InvalidComObjectException)
                {
                    // El documento puede haberse cerrado; no queda resaltado que retirar.
                }
                ComInterop.ReleaseOwned(ref set);
            }

            foreach (var reference in _references)
            {
                Reference? owned = reference;
                ComInterop.ReleaseOwned(ref owned);
            }
            _references.Clear();
        }

        /// <inheritdoc />
        public void Dispose() => Clear();
    }
}
