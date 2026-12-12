using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Library;
using SE_HardwareInserter.Core.Localization;
using SE_HardwareInserter.Core.Preferences;
using SE_HardwareInserter.SolidEdge;

namespace SE_HardwareInserter.AddIn.UI
{
    /// <summary>
    /// Librería de hardware y diámetros leídos, compartidos por los paneles de todos los ensamblajes
    /// abiertos. La carpeta se escanea fuera del hilo de Solid Edge y los eventos se entregan en él.
    /// </summary>
    internal sealed class SharedHardwareLibrary : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly SettingsStore _settingsStore = new SettingsStore();
        private readonly IReadOnlyList<string> _diameterPropertyNames;
        private readonly Dictionary<string, ShapeEntry> _shapes =
            new Dictionary<string, ShapeEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DiameterEntry> _diameters =
            new Dictionary<string, DiameterEntry>(StringComparer.OrdinalIgnoreCase);
        private IHardwareLibrary _library = new EmptyLibrary();
        private int _loadVersion;
        private bool _loading;
        private bool _diameterScanRunning;
        private bool _diameterScanPending;
        private bool _diametersStale = true;
        private volatile bool _disposed;

        /// <summary>Debe construirse en el hilo de la interfaz de Solid Edge.</summary>
        public SharedHardwareLibrary()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            var defaultsFile = LibraryDefaults.GetDefaultsFilePath();
            _diameterPropertyNames = LibraryDefaults.ReadDiameterPropertyNames(defaultsFile);

            // La carpeta elegida por el usuario prevalece; si falta, se usa la de la instalación.
            var initialRoot = LibraryDefaults.ResolveInitialRoot(
                _settingsStore.Load().RootPath,
                LibraryDefaults.ReadDefaultRootPath(defaultsFile));
            if (initialRoot != null) BeginLoad(initialRoot, persist: false);
        }

        /// <summary>Cambió la lista de archivos, la carpeta raíz o el estado de carga.</summary>
        public event EventHandler? Changed;

        /// <summary>Terminó una lectura de diámetros.</summary>
        public event EventHandler? DiametersRead;

        /// <summary>Error recuperable, ya redactado para mostrarlo.</summary>
        public event Action<string>? ErrorReported;

        public string RootPath => _library.RootPath;

        public IReadOnlyList<LibraryItem> Items => _library.Items;

        /// <summary>Se está escaneando una carpeta nueva.</summary>
        public bool IsLoading => _loading;

        public bool IsReadingDiameters => _diameterScanRunning;

        /// <summary>Diámetro nominal leído del archivo, o null si no se conoce.</summary>
        public double? GetDiameterMm(LibraryItem item)
        {
            return _diameters.TryGetValue(item.FullPath, out var entry) ? entry.DiameterMm : null;
        }

        /// <summary>
        /// Forma ya identificada del archivo (tornillo, o tuerca o arandela), o null si aún no se ha
        /// leído o el archivo cambió desde entonces. Vive solo en memoria, como el diámetro.
        /// </summary>
        public HardwareShape? GetShape(LibraryItem item)
        {
            if (!_shapes.TryGetValue(item.FullPath, out var entry)) return null;
            if (_diameters.TryGetValue(item.FullPath, out var version) &&
                (version.LastWriteUtc != entry.LastWriteUtc || version.Length != entry.Length))
            {
                return null;
            }
            return entry.Shape;
        }

        /// <summary>Guarda la forma identificada, ligada a la versión del archivo que se leyó.</summary>
        public void SetShape(LibraryItem item, HardwareShape shape)
        {
            try
            {
                var file = new FileInfo(item.FullPath);
                if (!file.Exists) return;
                _shapes[item.FullPath] = new ShapeEntry(file.LastWriteTimeUtc, file.Length, shape);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Sin versión legible no se guarda: se volverá a identificar.
            }
        }

        /// <summary>
        /// Cambia la carpeta raíz. La actual se conserva hasta que la nueva se haya escaneado; si
        /// falla, se notifica por <see cref="ErrorReported"/> y no cambia nada.
        /// </summary>
        public void ChangeRoot(string rootPath)
        {
            if (_disposed) return;
            BeginLoad(rootPath, persist: true);
        }

        private void BeginLoad(string rootPath, bool persist)
        {
            var version = ++_loadVersion;
            _loading = true;
            Changed?.Invoke(this, EventArgs.Empty);
            Task.Run(() => (IHardwareLibrary)new FileSystemFastenerLibrary(rootPath))
                .ContinueWith(task => _dispatcher.BeginInvoke(
                    new Action(() => OnLoaded(version, rootPath, persist, task))));
        }

        private void OnLoaded(int version, string rootPath, bool persist, Task<IHardwareLibrary> task)
        {
            var error = task.Exception?.GetBaseException();
            if (_disposed || version != _loadVersion)
            {
                if (error == null) task.Result.Dispose();
                return;
            }

            _loading = false;
            if (error != null)
            {
                ErrorReported?.Invoke(
                    L10n.T("The library could not be opened: ", "No se pudo abrir la librería: ", "De bibliotheek kon niet worden geopend: ", "Pustaka tidak dapat dibuka: ") + error.Message);
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }

            var previous = _library;
            previous.Changed -= OnLibraryChanged;
            previous.Error -= OnLibraryError;
            previous.Dispose();

            _library = task.Result;
            _library.Changed += OnLibraryChanged;
            _library.Error += OnLibraryError;
            _diametersStale = true;

            if (persist)
            {
                try
                {
                    _settingsStore.Update(settings => settings.RootPath = rootPath);
                }
                catch (Exception ex)
                {
                    ErrorReported?.Invoke(
                        L10n.T("The chosen folder could not be saved: ", "No se pudo guardar la carpeta elegida: ", "De gekozen map kon niet worden opgeslagen: ", "Folder yang dipilih tidak dapat disimpan: ") +
                        ex.Message);
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void OnLibraryChanged(object sender, EventArgs e)
        {
            // El FileSystemWatcher dispara en un hilo de pool.
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !ReferenceEquals(sender, _library)) return;
                _diametersStale = true;
                Changed?.Invoke(this, EventArgs.Empty);
            }));
        }

        private void OnLibraryError(object sender, LibraryErrorEventArgs e)
        {
            // Los fallos del watcher son recuperables: se conserva el snapshot y se avisa sin modal.
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !ReferenceEquals(sender, _library)) return;
                ErrorReported?.Invoke(
                    L10n.T("The library could not be refreshed: ", "No se pudo actualizar la librería: ", "De bibliotheek kon niet worden vernieuwd: ", "Pustaka tidak dapat dikemas kini: ") +
                    e.Exception.Message);
            }));
        }

        /// <summary>
        /// Obliga a la próxima <see cref="EnsureDiameterIndex"/> a comprobar de nuevo los archivos.
        /// El watcher no avisa de un archivo modificado sin cambiar de nombre.
        /// </summary>
        public void InvalidateDiameters()
        {
            _diametersStale = true;
        }

        /// <summary>
        /// Lee en segundo plano el diámetro de los archivos que aún no se conocen o han cambiado. No
        /// hace nada si la librería no ha cambiado desde la última lectura.
        /// </summary>
        public void EnsureDiameterIndex()
        {
            if (_disposed || !_diametersStale) return;
            if (_diameterScanRunning)
            {
                _diameterScanPending = true;
                return;
            }

            var pending = _library.Items
                .Select(item => new KeyValuePair<string, DiameterEntry?>(
                    item.FullPath,
                    _diameters.TryGetValue(item.FullPath, out var known) ? known : (DiameterEntry?)null))
                .ToList();
            _diametersStale = false;
            _diameterScanPending = false;
            if (pending.Count == 0) return;

            var propertyNames = _diameterPropertyNames;
            _diameterScanRunning = true;
            var thread = new Thread(() =>
            {
                var results = new List<KeyValuePair<string, DiameterEntry>>();
                foreach (var entry in pending)
                {
                    if (_disposed) return;
                    try
                    {
                        var file = new FileInfo(entry.Key);
                        if (!file.Exists) continue;
                        if (entry.Value.HasValue &&
                            entry.Value.Value.LastWriteUtc == file.LastWriteTimeUtc &&
                            entry.Value.Value.Length == file.Length)
                        {
                            continue;
                        }

                        var diameter = HardwarePropertyReader.TryReadNominalDiameterMm(entry.Key, propertyNames);
                        results.Add(new KeyValuePair<string, DiameterEntry>(
                            entry.Key,
                            new DiameterEntry(file.LastWriteTimeUtc, file.Length, diameter)));
                    }
                    catch (Exception)
                    {
                        // Un archivo ilegible queda sin diámetro conocido; no interrumpe al resto.
                    }
                }

                if (_disposed) return;
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    _diameterScanRunning = false;
                    if (_disposed) return;
                    foreach (var result in results) _diameters[result.Key] = result.Value;
                    DiametersRead?.Invoke(this, EventArgs.Empty);
                    if (_diameterScanPending) EnsureDiameterIndex();
                }));
            })
            {
                IsBackground = true,
                Name = "SE_HardwareInserter diameter scan",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _library.Changed -= OnLibraryChanged;
            _library.Error -= OnLibraryError;
            _library.Dispose();
        }
    }

    /// <summary>Forma identificada de un archivo de la librería y la versión de la que salió.</summary>
    internal readonly struct ShapeEntry
    {
        public ShapeEntry(DateTime lastWriteUtc, long length, HardwareShape shape)
        {
            LastWriteUtc = lastWriteUtc;
            Length = length;
            Shape = shape;
        }

        public DateTime LastWriteUtc { get; }

        public long Length { get; }

        public HardwareShape Shape { get; }
    }

    /// <summary>Diámetro leído de un archivo de la librería y la versión del archivo de la que salió.</summary>
    internal readonly struct DiameterEntry
    {
        public DiameterEntry(DateTime lastWriteUtc, long length, double? diameterMm)
        {
            LastWriteUtc = lastWriteUtc;
            Length = length;
            DiameterMm = diameterMm;
        }

        public DateTime LastWriteUtc { get; }

        public long Length { get; }

        /// <summary>Diámetro nominal, o null si el archivo no lo declara o no pudo leerse.</summary>
        public double? DiameterMm { get; }
    }

    /// <summary>
    /// Librería vacía para cuando aún no hay una carpeta raíz válida o se está cargando la primera.
    /// </summary>
    internal sealed class EmptyLibrary : IHardwareLibrary
    {
        public string RootPath => string.Empty;
        public IReadOnlyList<LibraryItem> Items { get; } = new List<LibraryItem>();
        public Exception? LastError => null;
#pragma warning disable CS0067
        public event EventHandler? Changed;
        public event EventHandler<LibraryErrorEventArgs>? Error;
#pragma warning restore CS0067
        public void Refresh() { }
        public void SetRootPath(string rootPath) { }
        public void Dispose() { }
    }
}
