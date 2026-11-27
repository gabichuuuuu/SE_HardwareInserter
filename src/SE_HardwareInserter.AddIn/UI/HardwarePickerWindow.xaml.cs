using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Library;
using SE_HardwareInserter.Core.Preferences;
using SE_HardwareInserter.SolidEdge;
using SolidEdgeFramework;

namespace SE_HardwareInserter.AddIn.UI
{
    /// <summary>
    /// Diálogo WPF no modal del add-in. «Detectar agujeros» activa en Solid Edge un comando de
    /// selección que solo reconoce operaciones o piezas; los agujeros encontrados se agrupan por
    /// diámetro, el árbol de la librería (archivos <c>.par</c> de la carpeta raíz) se reduce a lo
    /// que encaja en el grupo elegido y «Aceptar» coloca ese hardware, restringido, en cada agujero.
    /// </summary>
    public partial class HardwarePickerWindow : System.Windows.Window
    {
        private readonly SolidEdgeFramework.Application _solidEdgeApp;
        private readonly SolidEdgeHelper _solidEdgeHelper;
        private readonly LocalHardwareCache _localHardwareCache;
        private readonly SettingsStore _settingsStore;
        private readonly IAppLogger _logger;
        private readonly object _libraryErrorSync = new object();
        private IHardwareLibrary _library;
        private IHardwareLibrary? _pendingLibraryErrorSource;
        private Exception? _pendingLibraryError;
        private readonly List<DetectedHole> _holes = new List<DetectedHole>();
        private readonly HoleHighlighter _highlighter = new HoleHighlighter();
        private readonly Dictionary<string, DiameterEntry> _diameters =
            new Dictionary<string, DiameterEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly IReadOnlyList<string> _diameterPropertyNames;
        private LocateCommand? _locate;
        private bool _locatingGuidedFaces;
        private GuidedFacePicker? _guidedPicker;
        private PlacementBatch? _batch;
        private CapturedHoleGeometry? _pendingCapture;
        private bool _diameterScanRunning;
        private bool _diameterScanPending;
        private bool _refreshingGroups;
        private bool _closed;
        private int _fittingCount;
        private int _unknownDiameterCount;
        private InsertionSession? _pendingInsertion;
        private ISEApplicationEvents_Event? _applicationEvents;
        private bool _busy;
        private bool _copyInProgress;
        private bool _forceClosing;
        private bool _pendingCleanupOnly;
        private string _filter = string.Empty;
        private string? _selectedRelativePath;

        /// <summary>Construye el diálogo con la instancia de Solid Edge y el helper de inserción.</summary>
        public HardwarePickerWindow(SolidEdgeFramework.Application solidEdgeApp, SolidEdgeHelper solidEdgeHelper)
            : this(solidEdgeApp, solidEdgeHelper, NullAppLogger.Instance)
        {
        }

        public HardwarePickerWindow(
            SolidEdgeFramework.Application solidEdgeApp,
            SolidEdgeHelper solidEdgeHelper,
            IAppLogger logger)
        {
            _solidEdgeApp = solidEdgeApp ?? throw new ArgumentNullException(nameof(solidEdgeApp));
            _solidEdgeHelper = solidEdgeHelper ?? throw new ArgumentNullException(nameof(solidEdgeHelper));
            _localHardwareCache = new LocalHardwareCache();
            _settingsStore = new SettingsStore();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            InitializeComponent();

            // La carpeta elegida por el usuario prevalece; si falta, se usa la de la instalación.
            var settings = _settingsStore.Load();
            var initialRoot = LibraryDefaults.ResolveInitialRoot(
                settings.RootPath,
                LibraryDefaults.ReadDefaultRootPath(LibraryDefaults.GetDefaultsFilePath()));
            if (initialRoot != null)
            {
                _library = new FileSystemFastenerLibrary(initialRoot);
            }
            else
            {
                _library = new EmptyLibrary();
            }
            RootPathBox.Text = _library.RootPath;
            _diameterPropertyNames = LibraryDefaults.ReadDiameterPropertyNames(
                LibraryDefaults.GetDefaultsFilePath());

            SubscribeLibrary(_library);
            SubscribeApplicationEvents();
            RefreshTree();
            UpdateUiState();
        }

        private void SubscribeLibrary(IHardwareLibrary library)
        {
            library.Changed += OnLibraryChanged;
            library.Error += OnLibraryError;

            var lastError = library.LastError;
            if (lastError != null)
            {
                QueueLibraryError(library, lastError);
            }
        }

        private void UnsubscribeLibrary(IHardwareLibrary library)
        {
            library.Changed -= OnLibraryChanged;
            library.Error -= OnLibraryError;
        }

        private void OnLibraryChanged(object sender, EventArgs e)
        {
            // El FileSystemWatcher dispara en un hilo de pool; marshalar al hilo UI de WPF.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshTree();
                if (_holes.Count > 0) EnsureDiameterIndex();
            }));
        }

        private void OnLibraryError(object sender, LibraryErrorEventArgs e)
        {
            QueueLibraryError(sender as IHardwareLibrary ?? _library, e.Exception);
        }

        private void QueueLibraryError(IHardwareLibrary source, Exception exception)
        {
            lock (_libraryErrorSync)
            {
                if (ReferenceEquals(_pendingLibraryErrorSource, source)
                    && ReferenceEquals(_pendingLibraryError, exception))
                {
                    return;
                }

                _pendingLibraryErrorSource = source;
                _pendingLibraryError = exception;
            }

            // Los fallos del watcher son recuperables: conservar el snapshot y notificar sin modal.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                lock (_libraryErrorSync)
                {
                    if (!ReferenceEquals(_pendingLibraryErrorSource, source)
                        || !ReferenceEquals(_pendingLibraryError, exception))
                    {
                        return;
                    }

                    _pendingLibraryErrorSource = null;
                    _pendingLibraryError = null;
                }

                if (ReferenceEquals(_library, source))
                {
                    StatusText.Text = "No se pudo actualizar la librería: " + exception.Message;
                }
            }));
        }

        private void RefreshTree()
        {
            var hadPreviousTree = LibraryTree.ItemsSource is IEnumerable<LibraryTreeNode>;
            var expandedFolders = CaptureExpandedFolders();
            var group = HoleGroupsList.SelectedItem as HoleGroupItem;
            var onlyFitting = group != null && ShowAllCheckBox.IsChecked != true;
            var filtered = new List<LibraryItem>();
            _fittingCount = 0;
            _unknownDiameterCount = 0;
            foreach (var item in _library.Items)
            {
                if (!string.IsNullOrEmpty(_filter) &&
                    item.RelativePath.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                if (group != null)
                {
                    var diameter = _diameters.TryGetValue(item.FullPath, out var entry)
                        ? entry.DiameterMm
                        : null;
                    if (!diameter.HasValue)
                    {
                        _unknownDiameterCount++;
                        if (onlyFitting) continue;
                    }
                    else if (HoleFit.Fits(group.DiameterMm, diameter.Value))
                    {
                        _fittingCount++;
                    }
                    else if (onlyFitting)
                    {
                        continue;
                    }
                }
                filtered.Add(item);
            }

            var root = new LibraryFolderBuilder(string.Empty);
            foreach (var item in filtered)
            {
                var segments = item.RelativePath.Split(
                    new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                    StringSplitOptions.RemoveEmptyEntries);
                var folder = root;
                for (var index = 0; index < segments.Length - 1; index++)
                {
                    folder = folder.GetOrAddFolder(segments[index]);
                }
                folder.AddItem(item);
            }

            LibraryTree.ItemsSource = root.CreateChildren(
                _selectedRelativePath,
                expandedFolders,
                expandAll: !hadPreviousTree || onlyFitting);
            UpdateUiState();
        }

        private HashSet<string> CaptureExpandedFolders()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (LibraryTree.ItemsSource is IEnumerable<LibraryTreeNode> roots)
            {
                CaptureExpandedFolders(roots, paths);
            }
            return paths;
        }

        private static void CaptureExpandedFolders(
            IEnumerable<LibraryTreeNode> nodes,
            ISet<string> paths)
        {
            foreach (var category in nodes.OfType<CategoryNode>())
            {
                if (category.IsExpanded) paths.Add(category.RelativePath);
                CaptureExpandedFolders(category.Children, paths);
            }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Seleccione la carpeta raíz de la librería de hardware (.par)",
                ShowNewFolderButton = false,
            })
            {
                if (!string.IsNullOrWhiteSpace(_library.RootPath) && Directory.Exists(_library.RootPath))
                {
                    dialog.SelectedPath = _library.RootPath;
                }
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

                var newRoot = dialog.SelectedPath;
                try
                {
                    if (_library is FileSystemFastenerLibrary fs)
                    {
                        fs.SetRootPath(newRoot);
                    }
                    else
                    {
                        var newLibrary = new FileSystemFastenerLibrary(newRoot);
                        UnsubscribeLibrary(_library);
                        _library.Dispose();
                        _library = newLibrary;
                        SubscribeLibrary(_library);
                        RefreshTree();
                    }
                    RootPathBox.Text = newRoot;

                    // Persistir la preferencia.
                    var settings = new Settings { RootPath = newRoot };
                    _settingsStore.Save(settings);
                }
                catch (Exception ex)
                {
                    StatusText.Text = "Error al cambiar carpeta: " + ex.Message;
                }
            }
        }

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _filter = FilterBox.Text ?? string.Empty;
            RefreshTree();
        }

        private void LibraryTree_SelectedItemChanged(
            object sender,
            RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is LibraryItemNode itemNode)
            {
                _selectedRelativePath = itemNode.Item.RelativePath;
            }
            UpdateUiState();
        }

        private void ShowAllCheckBox_Click(object sender, RoutedEventArgs e)
        {
            RefreshTree();
        }

        private void HoleGroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingGroups) return;
            OnHoleGroupChanged();
            var fit = DescribeFit();
            if (!_busy && _pendingInsertion == null && fit.Length > 0) StatusText.Text = fit;
        }

        private void ClearHolesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;
            ClearHoles();
            StatusText.Text = "Lista de agujeros vaciada.";
        }

        private void DetectButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;
            if (_locate != null)
            {
                StopLocate();
                StatusText.Text = DescribeDetectionEnd();
                return;
            }

            try
            {
                // Exige un ensamblaje guardado antes de activar el comando en Solid Edge.
                SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
                var byPart = ScopePartRadio.IsChecked == true;
                StartLocate(byPart ? LocateTarget.Part : LocateTarget.Face, guidedFaces: false);
                StatusText.Text = byPart
                    ? "Haga clic en las piezas con agujeros. Clic derecho o Intro para terminar."
                    : "Haga clic en una cara de cada agujero; se toman los agujeros de su operación. " +
                      "Clic derecho o Intro para terminar.";
            }
            catch (Exception ex)
            {
                StopLocate();
                StatusText.Text = "No se pudo iniciar la detección: " + ex.Message;
            }
        }

        private void StartLocate(LocateTarget target, bool guidedFaces)
        {
            StopLocate();
            var locate = LocateCommand.Start(_solidEdgeApp, target, _logger);
            locate.Located += OnLocated;
            locate.Finished += OnLocateFinished;
            _locate = locate;
            _locatingGuidedFaces = guidedFaces;
            UpdateUiState();
        }

        private void StopLocate()
        {
            var locate = _locate;
            _locate = null;
            _locatingGuidedFaces = false;
            if (locate != null)
            {
                locate.Located -= OnLocated;
                locate.Finished -= OnLocateFinished;
                locate.Dispose();
            }
            if (!_closed) UpdateUiState();
        }

        private void OnLocateFinished()
        {
            // Llega dentro de un callback COM: el comando se termina después de salir de él.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_locate == null) return;
                var wasGuided = _locatingGuidedFaces;
                StopLocate();
                StatusText.Text = wasGuided
                    ? "Selección de caras interrumpida. Pulse «Seleccionar caras» para continuar, o «Cancelar»."
                    : DescribeDetectionEnd();
            }));
        }

        private string DescribeDetectionEnd()
        {
            if (_holes.Count == 0) return "Detección terminada sin agujeros.";
            var fit = DescribeFit();
            return "Detección terminada: " + _holes.Count + " agujero(s). Elija el hardware y pulse «Aceptar»." +
                (fit.Length > 0 ? " " + fit : string.Empty);
        }

        /// <summary>Recibe cada objeto localizado, dentro de un callback COM y en el hilo de la interfaz.</summary>
        private void OnLocated(object located)
        {
            try
            {
                if (_locatingGuidedFaces)
                {
                    OnGuidedFaceLocated(located);
                    return;
                }
                if (_busy || _pendingInsertion != null) return;

                var found = _solidEdgeHelper.DetectHoles(_solidEdgeApp, located, out var occupied);
                var occupiedNote = occupied > 0
                    ? " " + occupied + " agujero(s) omitido(s) porque ya tienen hardware."
                    : string.Empty;
                if (found.Count == 0)
                {
                    StatusText.Text = occupied > 0
                        ? "Todos esos agujeros (" + occupied + ") ya tienen hardware colocado."
                        : ScopePartRadio.IsChecked == true
                            ? "Esa pieza no tiene agujeros cilíndricos."
                            : "Esa operación no contiene agujeros. Haga clic en la pared del agujero o use «Pieza».";
                    return;
                }

                if (_holes.Count > 0 && !string.Equals(
                        _holes[0].AssemblyFullName,
                        found[0].AssemblyFullName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    ClearHoles();
                }

                var added = 0;
                var firstDiameter = found[0].DiameterMm;
                foreach (var hole in found)
                {
                    if (_holes.Any(existing => existing.Key == hole.Key))
                    {
                        hole.Dispose();
                    }
                    else
                    {
                        _holes.Add(hole);
                        added++;
                    }
                }

                RefreshHoleGroups(firstDiameter);
                EnsureDiameterIndex();
                var fit = DescribeFit();
                StatusText.Text = (added == 0
                        ? "Esos agujeros ya estaban en la lista."
                        : added + " agujero(s) añadido(s).") +
                    occupiedNote +
                    (fit.Length > 0 ? " " + fit : string.Empty);
            }
            catch (Exception ex)
            {
                StatusText.Text = "No se detectaron agujeros: " + ex.Message;
            }
        }

        private void RefreshHoleGroups(double? preferredDiameterMm)
        {
            var previous = (HoleGroupsList.SelectedItem as HoleGroupItem)?.DiameterMm;
            var groups = _holes
                .GroupBy(hole => Math.Round(hole.DiameterMm, 2))
                .OrderBy(group => group.Key)
                .Select(group => new HoleGroupItem(group.Key, group.ToList()))
                .ToList();
            var wanted = preferredDiameterMm ?? previous;

            _refreshingGroups = true;
            try
            {
                HoleGroupsList.ItemsSource = groups;
                HoleGroupsList.SelectedItem =
                    groups.FirstOrDefault(group =>
                        wanted.HasValue && Math.Abs(group.DiameterMm - Math.Round(wanted.Value, 2)) < 0.005)
                    ?? groups.FirstOrDefault();
            }
            finally
            {
                _refreshingGroups = false;
            }
            OnHoleGroupChanged();
        }

        private void OnHoleGroupChanged()
        {
            RefreshTree();
            UpdateHighlight();
        }

        private void UpdateHighlight()
        {
            try
            {
                if (HoleGroupsList.SelectedItem is HoleGroupItem group)
                {
                    _highlighter.Show(_solidEdgeApp, group.Holes);
                }
                else
                {
                    _highlighter.Clear();
                }
            }
            catch (Exception ex)
            {
                // El resaltado es solo una ayuda visual.
                LogError(
                    Guid.NewGuid().ToString("N"),
                    "highlight",
                    "No se pudo resaltar los agujeros detectados.",
                    ex,
                    "unavailable",
                    "unavailable");
            }
        }

        private void ClearHoles()
        {
            try
            {
                _highlighter.Clear();
            }
            catch (Exception)
            {
                // El documento puede estar cerrándose.
            }

            foreach (var hole in _holes) hole.Dispose();
            _holes.Clear();
            if (!_closed) RefreshHoleGroups(null);
        }

        private string DescribeFit()
        {
            if (!(HoleGroupsList.SelectedItem is HoleGroupItem group)) return string.Empty;
            if (_diameterScanRunning) return "Leyendo el diámetro del hardware de la librería...";

            var text = _fittingCount + " elemento(s) de la librería encajan en Ø" +
                group.DiameterMm.ToString("0.##") + ".";
            if (_unknownDiameterCount > 0)
            {
                text += " " + _unknownDiameterCount +
                    " no declaran su diámetro (marque «Mostrar toda la librería» para verlos).";
            }
            return text;
        }

        /// <summary>
        /// Lee en segundo plano el diámetro de los archivos de la librería que aún no se conocen o
        /// han cambiado. Solo se usa cuando hay agujeros que filtrar; el resultado vive en memoria.
        /// </summary>
        private void EnsureDiameterIndex()
        {
            if (_closed) return;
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
            if (pending.Count == 0) return;

            var propertyNames = _diameterPropertyNames;
            _diameterScanRunning = true;
            _diameterScanPending = false;
            var thread = new Thread(() =>
            {
                var results = new List<KeyValuePair<string, DiameterEntry>>();
                foreach (var entry in pending)
                {
                    if (_closed) return;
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

                if (_closed) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _diameterScanRunning = false;
                    if (_closed) return;
                    foreach (var result in results) _diameters[result.Key] = result.Value;
                    RefreshTree();
                    if (!_busy && _pendingInsertion == null && _holes.Count > 0)
                    {
                        var fit = DescribeFit();
                        if (fit.Length > 0) StatusText.Text = fit;
                    }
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

        private void LibraryTree_MouseDoubleClick(object sender, RoutedEventArgs e)
        {
            if (AcceptButton.IsEnabled)
            {
                AcceptButton_Click(sender, e);
            }
        }

        private async void AcceptButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;

            var item = GetSelectedLibraryItem();
            var group = HoleGroupsList.SelectedItem as HoleGroupItem;
            if (item == null || group == null)
            {
                StatusText.Text = "Detecte agujeros y elija un elemento de la librería.";
                return;
            }

            StopLocate();
            var operationId = Guid.NewGuid().ToString("N");
            var assemblyFullName = "unavailable";
            SetBusy(true);
            try
            {
                var identity = SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
                assemblyFullName = identity.FullName;
                var localCopy = await CopyToAssemblyAsync(item, operationId, identity);
                if (localCopy == null) return;

                _highlighter.Clear();
                _batch = new PlacementBatch(
                    item,
                    localCopy.LocalPath,
                    localCopy.Sha256,
                    group.Holes,
                    FlipSideCheckBox.IsChecked == true,
                    operationId,
                    identity.FullName);
                ContinueBatch();
            }
            catch (Exception ex)
            {
                LogError(operationId, "insert", "Falló la colocación de hardware.", ex, assemblyFullName, "unavailable");
                AbortBatch();
                HandlePendingInsertionFailure(ex, "Error al colocar", assemblyFullName, "unavailable");
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>
        /// Copia el hardware junto al ensamblaje fuera del hilo de Solid Edge. Devuelve null si la
        /// ventana se cerró durante la copia; lanza si el ensamblaje activo cambió entretanto.
        /// </summary>
        private async Task<LocalHardwareCopy?> CopyToAssemblyAsync(
            LibraryItem item,
            string operationId,
            AssemblyIdentity identity)
        {
            StatusText.Text = "Copiando y verificando el archivo de hardware...";
            LogInfo(operationId, "copy", "Comienza la copia local de hardware.", identity.FullName, "unavailable");
            _copyInProgress = true;
            LocalHardwareCopy localCopy;
            try
            {
                var assemblyDirectory = identity.Directory;
                localCopy = await Task.Run(() =>
                    _localHardwareCache.EnsureLocalCopy(assemblyDirectory, item));
            }
            finally
            {
                _copyInProgress = false;
            }
            LogInfo(operationId, "copy", "Copia local verificada.", identity.FullName, localCopy.Sha256);

            if (_forceClosing || !IsLoaded)
            {
                LogInfo(
                    operationId,
                    "copy",
                    "La ventana se cerró durante la copia; no se iniciará ninguna operación COM.",
                    identity.FullName,
                    localCopy.Sha256);
                return null;
            }

            var current = SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
            if (!string.Equals(current.Directory, identity.Directory, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(current.FullName, identity.FullName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "El ensamblaje activo cambió durante la copia. No se insertó ningún elemento; vuelva a intentarlo en el ensamblaje actual.");
            }
            return localCopy;
        }

        /// <summary>
        /// Coloca el hardware en los agujeros pendientes de la serie. Se detiene, con la inserción
        /// provisional viva, cuando el hardware necesita que el usuario elija sus caras.
        /// </summary>
        private void ContinueBatch()
        {
            var batch = _batch;
            if (batch == null) return;

            while (batch.Remaining.Count > 0)
            {
                var hole = batch.Remaining.Peek();
                var end = HoleSideSelector.Choose(
                    hole.HasSupportAtMinimum,
                    hole.HasSupportAtMaximum,
                    hole.WiderAtMinimum,
                    hole.WiderAtMaximum,
                    SolidEdgeHelper.GetAxisTowardsViewer(_solidEdgeApp, hole),
                    batch.Flip);
                if (end == null)
                {
                    batch.Remaining.Dequeue();
                    batch.WithoutSupport++;
                    continue;
                }

                try
                {
                    _pendingCapture = _solidEdgeHelper.CreateCapture(_solidEdgeApp, hole, end.Value);
                    var session = _solidEdgeHelper.BeginInsertion(
                        _solidEdgeApp,
                        batch.LocalPath,
                        batch.NextOperationId());
                    _pendingInsertion = session;
                    _pendingCleanupOnly = false;

                    if (batch.ManualFaces != null)
                    {
                        session.ApplyFaceConstraints(_pendingCapture, batch.ManualFaces);
                    }
                    else
                    {
                        var resolution = session.TryApplyAutomaticConstraints(_pendingCapture);
                        if (resolution != AutomaticResolution.Resolved)
                        {
                            EnterGuidedSelection(resolution, session.LastAutomaticResolutionMessage);
                            return;
                        }
                    }
                    MarkCurrentHolePlaced(batch);
                }
                catch (Exception ex)
                {
                    LogError(
                        batch.OperationId,
                        "insert",
                        "Falló la colocación en un agujero.",
                        ex,
                        batch.AssemblyFullName,
                        batch.Sha256);
                    var rollback = GetRollbackResult(ex);
                    if (_pendingInsertion != null && rollback != null && !rollback.CleanupComplete)
                    {
                        AbortBatch();
                        HandlePendingInsertionFailure(ex, "Error al colocar", batch.AssemblyFullName, batch.Sha256);
                        return;
                    }

                    DisposePendingInsertion();
                    batch.Remaining.Dequeue();
                    batch.Failures.Add(
                        ex is InsertionOperationException operation && operation.InnerException != null
                            ? operation.InnerException.Message
                            : ex.Message);
                }
            }

            FinishBatch();
        }

        private void MarkCurrentHolePlaced(PlacementBatch batch)
        {
            CompletePendingInsertion();
            var hole = batch.Remaining.Dequeue();
            batch.Placed++;
            _holes.Remove(hole);
            hole.Dispose();
        }

        private void FinishBatch()
        {
            var batch = _batch;
            _batch = null;
            if (batch == null) return;

            var text = "Colocados " + batch.Placed + " de " + batch.Total + ": " + batch.Item.Filename + ".";
            if (batch.WithoutSupport > 0)
            {
                text += " " + batch.WithoutSupport + " sin cara plana de apoyo (no se colocan).";
            }
            if (batch.Failures.Count > 0)
            {
                text += " " + batch.Failures.Count + " con error: " + batch.Failures[0];
            }
            batch.Dispose();
            _guidedPicker?.Dispose();
            _guidedPicker = null;
            RefreshHoleGroups(null);
            StatusText.Text = text;
        }

        /// <summary>Abandona la serie en curso sin tocar la inserción provisional, si la hay.</summary>
        private void AbortBatch()
        {
            var batch = _batch;
            _batch = null;
            batch?.Dispose();
            _guidedPicker?.Dispose();
            _guidedPicker = null;
            if (batch != null && !_closed) RefreshHoleGroups(null);
        }

        private void EnterGuidedSelection(AutomaticResolution resolution, string details)
        {
            _guidedPicker?.Dispose();
            _guidedPicker = new GuidedFacePicker();
            var reason = resolution == AutomaticResolution.Ambiguous
                ? "La geometría de este hardware es ambigua."
                : "No se reconocieron el vástago y el asiento de este hardware.";
            GuidedInstructionsText.Text =
                reason + (string.IsNullOrWhiteSpace(details) ? string.Empty : " " + details) +
                " Haga clic en Solid Edge sobre la cara cilíndrica del vástago y después sobre la cara " +
                "plana de asiento de la pieza recién insertada. Se usarán las mismas caras en el resto de agujeros.";
            try
            {
                StartLocate(LocateTarget.Face, guidedFaces: true);
                StatusText.Text = "Esperando la cara cilíndrica del vástago...";
            }
            catch (Exception ex)
            {
                StopLocate();
                StatusText.Text = "No se pudo activar la selección de caras: " + ex.Message +
                    " Pulse «Seleccionar caras» para reintentar.";
            }
        }

        private void OnGuidedFaceLocated(object located)
        {
            var session = _pendingInsertion;
            var picker = _guidedPicker;
            var batch = _batch;
            if (_busy || session == null || picker == null || batch == null || _pendingCleanupOnly) return;

            ManualScrewFaces? faces;
            try
            {
                faces = picker.Offer(located, session);
            }
            catch (InvalidOperationException ex)
            {
                StatusText.Text = ex.Message;
                return;
            }

            if (faces == null)
            {
                StatusText.Text = "Vástago seleccionado. Ahora haga clic en la cara plana de asiento.";
                return;
            }

            batch.ManualFaces?.Dispose();
            batch.ManualFaces = faces;
            // Las restricciones se aplican fuera del callback COM del clic.
            Dispatcher.BeginInvoke(new Action(ApplyManualFacesAndContinue));
        }

        private void ApplyManualFacesAndContinue()
        {
            var session = _pendingInsertion;
            var batch = _batch;
            var capture = _pendingCapture;
            if (_busy || session == null || capture == null || batch?.ManualFaces == null) return;

            StopLocate();
            SetBusy(true);
            try
            {
                session.ApplyFaceConstraints(capture, batch.ManualFaces);
                MarkCurrentHolePlaced(batch);
                ContinueBatch();
            }
            catch (Exception ex)
            {
                LogError(
                    batch.OperationId,
                    "guided",
                    "Fallaron las restricciones con las caras elegidas a mano.",
                    ex,
                    batch.AssemblyFullName,
                    batch.Sha256);
                AbortBatch();
                HandlePendingInsertionFailure(
                    ex,
                    "No se pudieron aplicar las restricciones",
                    batch.AssemblyFullName,
                    batch.Sha256);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void PickFacesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion == null || _batch == null || _pendingCleanupOnly || _locate != null) return;

            _guidedPicker?.Dispose();
            _guidedPicker = new GuidedFacePicker();
            try
            {
                StartLocate(LocateTarget.Face, guidedFaces: true);
                StatusText.Text = "Esperando la cara cilíndrica del vástago...";
            }
            catch (Exception ex)
            {
                StopLocate();
                StatusText.Text = "No se pudo activar la selección de caras: " + ex.Message;
            }
        }

        private async void InsertFreeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;

            var item = GetSelectedLibraryItem();
            if (item == null)
            {
                StatusText.Text = "Seleccione un archivo .par del árbol.";
                return;
            }

            StopLocate();
            var operationId = Guid.NewGuid().ToString("N");
            var assemblyFullName = "unavailable";
            var sha256 = "unavailable";
            SetBusy(true);
            try
            {
                var identity = SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
                assemblyFullName = identity.FullName;
                var localCopy = await CopyToAssemblyAsync(item, operationId, identity);
                if (localCopy == null) return;
                sha256 = localCopy.Sha256;

                var session = _solidEdgeHelper.BeginInsertion(_solidEdgeApp, localCopy.LocalPath, operationId);
                _pendingInsertion = session;
                _pendingCleanupOnly = false;
                session.CommitFree();
                CompletePendingInsertion();
                StatusText.Text = "Insertado libremente: " + item.Filename + ".";
            }
            catch (Exception ex)
            {
                LogError(operationId, "insert", "Falló la inserción libre.", ex, assemblyFullName, sha256);
                HandlePendingInsertionFailure(ex, "Error al insertar", assemblyFullName, sha256);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void KeepFreeButton_Click(object sender, RoutedEventArgs e)
        {
            var pendingInsertion = _pendingInsertion;
            if (_busy || pendingInsertion == null) return;

            StopLocate();
            SetBusy(true);
            try
            {
                pendingInsertion.CommitFree();
                CompletePendingInsertion();
                AbortBatch();
                StatusText.Text = "Pieza conservada sin restricciones; el resto de agujeros sigue en la lista.";
            }
            catch (Exception ex)
            {
                AbortBatch();
                HandlePendingInsertionFailure(
                    ex,
                    "No se pudo conservar la inserción libre",
                    pendingInsertion.AssemblyFullName,
                    "unavailable");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void CancelPendingButton_Click(object sender, RoutedEventArgs e)
        {
            var pendingInsertion = _pendingInsertion;
            if (_busy || pendingInsertion == null) return;

            StopLocate();
            SetBusy(true);
            try
            {
                var rollback = pendingInsertion.Rollback();
                if (rollback.CleanupComplete)
                {
                    DisposePendingInsertion();
                    AbortBatch();
                    StatusText.Text = "Colocación cancelada; la pieza provisional se eliminó.";
                }
            }
            catch (Exception ex)
            {
                _pendingCleanupOnly = true;
                AbortBatch();
                GuidedInstructionsText.Text =
                    "La occurrence provisional no pudo eliminarse. Pulse 'Cancelar' para reintentar " +
                    "o elimínela manualmente en Solid Edge antes de cerrar.";
                LogError(
                    pendingInsertion.OperationId,
                    "rollback-incomplete",
                    "La cancelación dejó una inserción pendiente para reintento o limpieza manual.",
                    ex,
                    pendingInsertion.AssemblyFullName,
                    "unavailable");
                StatusText.Text = FormatInsertionError("No se pudo cancelar completamente la inserción", ex);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private LibraryItem? GetSelectedLibraryItem()
        {
            if (LibraryTree.SelectedItem is LibraryItemNode fileNode) return fileNode.Item;
            return null;
        }

        private void CompletePendingInsertion()
        {
            var completed = _pendingInsertion;
            var capture = _pendingCapture;
            _pendingInsertion = null;
            _pendingCapture = null;
            _pendingCleanupOnly = false;
            completed?.Dispose();
            capture?.Dispose();
        }

        private void DisposePendingInsertion()
        {
            var pending = _pendingInsertion;
            var capture = _pendingCapture;
            _pendingInsertion = null;
            _pendingCapture = null;
            _pendingCleanupOnly = false;
            pending?.Dispose();
            capture?.Dispose();
        }

        private void HandlePendingInsertionFailure(
            Exception exception,
            string messagePrefix,
            string assemblyFullName,
            string sha256)
        {
            var rollback = GetRollbackResult(exception);
            var pendingInsertion = _pendingInsertion;
            if (pendingInsertion != null && rollback != null && !rollback.CleanupComplete)
            {
                _pendingCleanupOnly = true;
                GuidedInstructionsText.Text =
                    "La occurrence provisional sigue en el ensamblaje. Pulse 'Cancelar' para reintentar " +
                    "la limpieza o elimínela manualmente en Solid Edge.";
                LogError(
                    pendingInsertion.OperationId,
                    "cleanup-incomplete",
                    "La occurrence provisional permanece tras un fallo; se conserva la sesión para reintentar el rollback.",
                    exception,
                    assemblyFullName,
                    sha256);
                StatusText.Text = FormatInsertionError(messagePrefix, exception) +
                    " La sesión permanece disponible para reintentar con 'Cancelar'.";
                return;
            }

            DisposePendingInsertion();
            StatusText.Text = FormatInsertionError(messagePrefix, exception);
        }

        private static RollbackResult? GetRollbackResult(Exception exception)
        {
            if (exception is InsertionOperationException operationException)
            {
                return operationException.Rollback;
            }
            if (exception is InsertionRollbackException rollbackException)
            {
                return rollbackException.Result;
            }
            return null;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UpdateUiState();
        }

        private void UpdateUiState()
        {
            var hasPendingInsertion = _pendingInsertion != null;
            var normalControlsEnabled = !_busy && !hasPendingInsertion;
            var detecting = _locate != null && !_locatingGuidedFaces;
            var group = HoleGroupsList.SelectedItem as HoleGroupItem;
            var item = GetSelectedLibraryItem();

            RootPathBox.IsEnabled = normalControlsEnabled;
            BrowseButton.IsEnabled = normalControlsEnabled;
            FilterBox.IsEnabled = normalControlsEnabled;
            ShowAllCheckBox.IsEnabled = normalControlsEnabled;
            LibraryTree.IsEnabled = normalControlsEnabled;
            DetectButton.IsEnabled = normalControlsEnabled;
            DetectButton.Content = detecting ? "Terminar detección" : "Detectar agujeros";
            ScopeFeatureRadio.IsEnabled = normalControlsEnabled && !detecting;
            ScopePartRadio.IsEnabled = normalControlsEnabled && !detecting;
            HoleGroupsList.IsEnabled = normalControlsEnabled;
            FlipSideCheckBox.IsEnabled = normalControlsEnabled;
            ClearHolesButton.IsEnabled = normalControlsEnabled && _holes.Count > 0;
            AcceptButton.IsEnabled = normalControlsEnabled
                && item != null
                && group != null
                && group.ConstrainableCount > 0;
            InsertFreeButton.IsEnabled = normalControlsEnabled && item != null;

            if (group == null)
            {
                SelectionInfo.Text = "Detecte agujeros para colocar con restricciones.";
            }
            else if (item == null)
            {
                SelectionInfo.Text = "Elija en el árbol qué colocar en " + group.ShortLabel + ".";
            }
            else
            {
                SelectionInfo.Text = item.Filename + " → " + group.ShortLabel;
            }

            GuidedPanel.Visibility = hasPendingInsertion ? Visibility.Visible : Visibility.Collapsed;
            PickFacesButton.IsEnabled = !_busy && hasPendingInsertion && !_pendingCleanupOnly
                && _batch != null && _locate == null;
            KeepFreeButton.IsEnabled = !_busy && hasPendingInsertion && !_pendingCleanupOnly;
            CancelPendingButton.IsEnabled = !_busy && hasPendingInsertion;
        }

        private static string FormatInsertionError(string prefix, Exception exception)
        {
            if (exception is InsertionOperationException operationException)
            {
                var originalMessage = operationException.InnerException?.Message ?? operationException.Message;
                return prefix + ": " + originalMessage +
                    " La limpieza quedó incompleta; revise y elimine cualquier elemento provisional del ensamblaje.";
            }
            if (exception is InsertionRollbackException)
            {
                return prefix + ": " + exception.Message +
                    " Revise y elimine cualquier elemento provisional que permanezca en el ensamblaje.";
            }
            return prefix + ": " + exception.Message;
        }

        /// <summary>Cierra la ventana durante la descarga sin permitir continuación COM tras una copia.</summary>
        public void CloseForDisconnection()
        {
            _forceClosing = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_forceClosing && _copyInProgress)
            {
                e.Cancel = true;
                StatusText.Text = "Espere a que termine la copia antes de cerrar la ventana.";
                base.OnClosing(e);
                return;
            }

            var pendingInsertion = _pendingInsertion;
            if (pendingInsertion != null)
            {
                if (_forceClosing)
                {
                    try
                    {
                        var rollback = pendingInsertion.Rollback();
                        if (rollback.CleanupComplete && pendingInsertion.LastRollbackDiagnostics.Count > 0)
                        {
                            LogInfo(
                                pendingInsertion.OperationId,
                                "rollback-warning",
                                "El rollback se completó con diagnósticos intermedios.",
                                pendingInsertion.AssemblyFullName,
                                "unavailable");
                        }
                    }
                    catch (InsertionRollbackException ex)
                    {
                        LogError(
                            pendingInsertion.OperationId,
                            "rollback-incomplete",
                            "La descarga no pudo completar el rollback de la inserción pendiente.",
                            ex,
                            pendingInsertion.AssemblyFullName,
                            "unavailable");
                    }
                    catch (Exception ex)
                    {
                        LogError(
                            pendingInsertion.OperationId,
                            "rollback",
                            "Falló el rollback durante la descarga.",
                            ex,
                            pendingInsertion.AssemblyFullName,
                            "unavailable");
                    }
                    finally
                    {
                        DisposePendingInsertion();
                    }
                }
                else
                {
                    try
                    {
                        pendingInsertion.Rollback();
                        DisposePendingInsertion();
                    }
                    catch (Exception ex)
                    {
                        _pendingCleanupOnly = true;
                        e.Cancel = true;
                        UpdateUiState();
                        LogError(
                            pendingInsertion.OperationId,
                            "rollback-incomplete",
                            "No se pudo limpiar la inserción pendiente al cerrar.",
                            ex,
                            pendingInsertion.AssemblyFullName,
                            "unavailable");
                        StatusText.Text = FormatInsertionError(
                            "No se puede cerrar porque la limpieza quedó incompleta",
                            ex);
                        MessageBox.Show(
                            this,
                            StatusText.Text,
                            "SE_HardwareInserter",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        base.OnClosing(e);
                        return;
                    }
                }
            }

            base.OnClosing(e);
        }

        private void SubscribeApplicationEvents()
        {
            try
            {
                _applicationEvents = (ISEApplicationEvents_Event)_solidEdgeApp.ApplicationEvents;
                _applicationEvents.BeforeDocumentClose += OnBeforeDocumentClose;
            }
            catch (Exception ex)
            {
                _applicationEvents = null;
                LogError(
                    Guid.NewGuid().ToString("N"),
                    "events",
                    "No se pudo suscribir BeforeDocumentClose; la captura se liberará al cerrar la ventana.",
                    ex,
                    "unavailable",
                    "unavailable");
            }
        }

        private void UnsubscribeApplicationEvents()
        {
            var events = _applicationEvents;
            _applicationEvents = null;
            if (events == null) return;
            try
            {
                events.BeforeDocumentClose -= OnBeforeDocumentClose;
            }
            catch (Exception)
            {
                // Durante la descarga Solid Edge puede haber liberado ya el punto de conexión.
            }
        }

        /// <summary>
        /// Libera los agujeros detectados y revierte la inserción pendiente antes de que Solid Edge
        /// cierre su documento, para no retener objetos de un documento que ya no existe.
        /// </summary>
        private void OnBeforeDocumentClose(object theDocument)
        {
            try
            {
                if (theDocument == null) return;

                var capture = _pendingCapture;
                var affectsPending = capture != null && capture.BelongsTo(theDocument);
                var affectsHoles = _holes.Count > 0
                    && theDocument is SolidEdgeAssembly.AssemblyDocument assembly
                    && string.Equals(assembly.FullName, _holes[0].AssemblyFullName, StringComparison.OrdinalIgnoreCase);
                if (!affectsPending && !affectsHoles) return;

                StopLocate();
                AbortBatch();
                DisposePendingInsertion();
                ClearHoles();
                StatusText.Text = "Se cerró el ensamblaje de la detección; vuelva a detectar los agujeros.";
                UpdateUiState();
            }
            catch (Exception ex)
            {
                LogError(
                    Guid.NewGuid().ToString("N"),
                    "document-close",
                    "No se pudieron liberar los agujeros al cerrar su documento.",
                    ex,
                    "unavailable",
                    "unavailable");
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _closed = true;
            UnsubscribeApplicationEvents();
            StopLocate();
            AbortBatch();
            DisposePendingInsertion();
            ClearHoles();
            _highlighter.Dispose();
            UnsubscribeLibrary(_library);
            _library.Dispose();
            base.OnClosed(e);
        }

        private void LogInfo(
            string operationId,
            string phase,
            string message,
            string assemblyFullName,
            string sha256)
        {
            try
            {
                _logger.Info(
                    operationId,
                    phase,
                    message,
                    context: BuildLogContext(null, assemblyFullName, sha256));
            }
            catch (Exception)
            {
                // El diagnóstico inyectado no puede alterar el flujo de la ventana.
            }
        }

        private void LogError(
            string operationId,
            string phase,
            string message,
            Exception? exception,
            string assemblyFullName,
            string sha256)
        {
            try
            {
                _logger.Error(
                    operationId,
                    phase,
                    message,
                    exception,
                    BuildLogContext(exception, assemblyFullName, sha256));
            }
            catch (Exception)
            {
                // El diagnóstico inyectado no puede alterar el flujo de la ventana.
            }
        }

        private IReadOnlyDictionary<string, string> BuildLogContext(
            Exception? exception,
            string assemblyFullName,
            string sha256)
        {
            string solidEdgeVersion;
            try
            {
                solidEdgeVersion = _solidEdgeApp.Version ?? "unavailable";
            }
            catch (Exception)
            {
                solidEdgeVersion = "unavailable";
            }

            return new Dictionary<string, string>
            {
                ["document"] = assemblyFullName,
                ["hresult"] = exception == null ? "unavailable" : exception.HResult.ToString(),
                ["sha256"] = sha256,
                ["solidEdgeVersion"] = solidEdgeVersion,
            };
        }
    }

    /// <summary>Agujeros detectados del mismo diámetro, tal como se ofrecen en la lista.</summary>
    public sealed class HoleGroupItem
    {
        public HoleGroupItem(double diameterMm, IReadOnlyList<DetectedHole> holes)
        {
            DiameterMm = diameterMm;
            Holes = holes ?? throw new ArgumentNullException(nameof(holes));
            ConstrainableCount = holes.Count(hole => hole.CanBeConstrained);

            var culture = System.Globalization.CultureInfo.CurrentCulture;
            ShortLabel = string.Format(
                culture,
                "{0} agujero(s) Ø{1:0.##}",
                ConstrainableCount,
                diameterMm);
            var details = new List<string>();
            var counterbored = holes.Count(hole => hole.HasCounterbore);
            if (counterbored > 0) details.Add(counterbored + " con refrentado");
            var withoutSupport = holes.Count - ConstrainableCount;
            if (withoutSupport > 0) details.Add(withoutSupport + " sin cara plana de apoyo");
            Label = string.Format(culture, "Ø{0:0.##} mm — {1} agujero(s)", diameterMm, holes.Count)
                + (details.Count > 0 ? " (" + string.Join(", ", details) + ")" : string.Empty);
        }

        public double DiameterMm { get; }

        public IReadOnlyList<DetectedHole> Holes { get; }

        /// <summary>Agujeros del grupo con cara de apoyo, que son los que se pueden restringir.</summary>
        public int ConstrainableCount { get; }

        public string Label { get; }

        public string ShortLabel { get; }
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

    /// <summary>Colocación en curso de un mismo hardware en una serie de agujeros.</summary>
    internal sealed class PlacementBatch : IDisposable
    {
        private int _sequence;

        public PlacementBatch(
            LibraryItem item,
            string localPath,
            string sha256,
            IEnumerable<DetectedHole> holes,
            bool flip,
            string operationId,
            string assemblyFullName)
        {
            Item = item;
            LocalPath = localPath;
            Sha256 = sha256;
            Remaining = new Queue<DetectedHole>(holes);
            Total = Remaining.Count;
            Flip = flip;
            OperationId = operationId;
            AssemblyFullName = assemblyFullName;
        }

        public LibraryItem Item { get; }

        public string LocalPath { get; }

        public string Sha256 { get; }

        public Queue<DetectedHole> Remaining { get; }

        public int Total { get; }

        public bool Flip { get; }

        public string OperationId { get; }

        public string AssemblyFullName { get; }

        public int Placed { get; set; }

        public int WithoutSupport { get; set; }

        public List<string> Failures { get; } = new List<string>();

        /// <summary>Caras elegidas a mano para este hardware; se reutilizan en el resto de agujeros.</summary>
        public ManualScrewFaces? ManualFaces { get; set; }

        /// <summary>Identificador de diagnóstico de la siguiente inserción de la serie.</summary>
        public string NextOperationId()
        {
            _sequence++;
            return OperationId + "-" + _sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            ManualFaces?.Dispose();
            ManualFaces = null;
        }
    }

    /// <summary>Base enlazable para conservar selección y expansión al reconstruir el árbol.</summary>
    public abstract class LibraryTreeNode
    {
        public bool IsSelected { get; set; }
        public bool IsExpanded { get; set; }
    }

    /// <summary>Nodo de categoría recursiva en el árbol.</summary>
    public sealed class CategoryNode : LibraryTreeNode
    {
        public CategoryNode(
            string name,
            string relativePath,
            IReadOnlyList<LibraryTreeNode> children,
            bool isExpanded)
        {
            Name = name;
            RelativePath = relativePath;
            Children = children;
            IsExpanded = isExpanded;
        }
        public string Name { get; }
        public string RelativePath { get; }
        public IReadOnlyList<LibraryTreeNode> Children { get; }
    }

    /// <summary>Nodo hoja del árbol: un archivo .par concreto.</summary>
    public sealed class LibraryItemNode : LibraryTreeNode
    {
        public LibraryItemNode(LibraryItem item, bool isSelected)
        {
            Item = item;
            Label = item.Filename;
            ToolTip = item.RelativePath;
            IsSelected = isSelected;
        }
        public LibraryItem Item { get; }
        public string Label { get; }
        public string ToolTip { get; }
    }

    internal sealed class LibraryFolderBuilder
    {
        private readonly Dictionary<string, LibraryFolderBuilder> _folders =
            new Dictionary<string, LibraryFolderBuilder>(StringComparer.OrdinalIgnoreCase);
        private readonly List<LibraryItem> _items = new List<LibraryItem>();

        public LibraryFolderBuilder(string name)
            : this(name, string.Empty)
        {
        }

        private LibraryFolderBuilder(string name, string relativePath)
        {
            Name = name;
            RelativePath = relativePath;
        }

        public string Name { get; }
        public string RelativePath { get; }

        public LibraryFolderBuilder GetOrAddFolder(string name)
        {
            if (!_folders.TryGetValue(name, out var folder))
            {
                var relativePath = string.IsNullOrEmpty(RelativePath)
                    ? name
                    : Path.Combine(RelativePath, name);
                folder = new LibraryFolderBuilder(name, relativePath);
                _folders.Add(name, folder);
            }
            return folder;
        }

        public void AddItem(LibraryItem item)
        {
            _items.Add(item);
        }

        public IReadOnlyList<LibraryTreeNode> CreateChildren(
            string? selectedRelativePath,
            ISet<string> expandedFolders,
            bool expandAll)
        {
            var children = new List<LibraryTreeNode>();
            children.AddRange(_folders.Values
                .OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
                .Select(folder => new CategoryNode(
                    folder.Name,
                    folder.RelativePath,
                    folder.CreateChildren(selectedRelativePath, expandedFolders, expandAll),
                    expandAll || expandedFolders.Contains(folder.RelativePath))));
            children.AddRange(_items
                .OrderBy(item => item.Filename, StringComparer.OrdinalIgnoreCase)
                .Select(item => new LibraryItemNode(
                    item,
                    string.Equals(
                        item.RelativePath,
                        selectedRelativePath,
                        StringComparison.OrdinalIgnoreCase))));
            return children;
        }
    }

    /// <summary>
    /// Implementación vacía de <see cref="IHardwareLibrary"/> para cuando el usuario aún no ha
    /// configurado una carpeta raíz válida. Evita que el diálogo falle al arrancar sin configuración.
    /// </summary>
    internal sealed class EmptyLibrary : IHardwareLibrary
    {
        public string RootPath => string.Empty;
        public IReadOnlyList<LibraryItem> Items => new List<LibraryItem>();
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
