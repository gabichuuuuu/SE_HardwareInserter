using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Geometry;
using SE_HardwareInserter.Core.Library;
using SE_HardwareInserter.Core.Updates;
using SE_HardwareInserter.SolidEdge;
using SolidEdgeFramework;

namespace SE_HardwareInserter.AddIn.UI
{
    /// <summary>
    /// Panel WPF del add-in, alojado en una página acoplable de Solid Edge, una por ensamblaje.
    /// «Detectar agujeros» activa en Solid Edge un comando de selección que solo reconoce
    /// operaciones o piezas; los agujeros encontrados se agrupan por diámetro, el árbol de la
    /// librería (archivos <c>.par</c> de la carpeta raíz) se reduce a lo que encaja en el grupo
    /// elegido y «Aceptar» coloca ese hardware, restringido, en cada agujero.
    /// </summary>
    public partial class HardwarePickerControl : UserControl
    {
        private readonly SolidEdgeFramework.Application _solidEdgeApp;
        private readonly SolidEdgeHelper _solidEdgeHelper;
        private readonly LocalHardwareCache _localHardwareCache;
        private readonly SharedHardwareLibrary _library;
        private readonly UpdateNotifier _updates;
        private readonly IAppLogger _logger;
        private readonly DispatcherTimer _filterTimer;
        private readonly List<DetectedHole> _holes = new List<DetectedHole>();
        private readonly HoleHighlighter _highlighter = new HoleHighlighter();
        private LocateCommand? _locate;
        private bool _locatingGuidedFaces;
        private GuidedFacePicker? _guidedPicker;
        private PlacementBatch? _batch;
        private CapturedHoleGeometry? _pendingCapture;
        private bool _refreshingGroups;
        private bool _closed;
        private int _fittingCount;
        private int _unknownDiameterCount;
        private InsertionSession? _pendingInsertion;
        private ISEApplicationEvents_Event? _applicationEvents;
        private bool _busy;
        private bool _forceClosing;
        private bool _pendingCleanupOnly;
        private string _filter = string.Empty;
        private string? _selectedRelativePath;
        private LibraryItem? _selectedItem;
        private bool _awaitingLibrary;
        private Point? _dragStart;
        private LibraryItem? _dragItem;
        private bool _dragging;
        private readonly HashSet<string> _userExpandedFolders =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _treeForceExpanded;

        internal HardwarePickerControl(
            SolidEdgeFramework.Application solidEdgeApp,
            SolidEdgeHelper solidEdgeHelper,
            SharedHardwareLibrary library,
            UpdateNotifier updates,
            IAppLogger logger)
        {
            _solidEdgeApp = solidEdgeApp ?? throw new ArgumentNullException(nameof(solidEdgeApp));
            _solidEdgeHelper = solidEdgeHelper ?? throw new ArgumentNullException(nameof(solidEdgeHelper));
            _library = library ?? throw new ArgumentNullException(nameof(library));
            _updates = updates ?? throw new ArgumentNullException(nameof(updates));
            _localHardwareCache = new LocalHardwareCache();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            InitializeComponent();

            // Filtrar reconstruye el árbol: se espera a que el usuario deje de teclear.
            _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _filterTimer.Tick += (_, _) =>
            {
                _filterTimer.Stop();
                RefreshTree();
            };

            _library.Changed += OnLibraryChanged;
            _library.DiametersRead += OnDiametersRead;
            _library.ErrorReported += OnLibraryError;
            _updates.Changed += OnUpdateChanged;
            SubscribeApplicationEvents();
            RootPathBox.Text = _library.RootPath;
            RefreshTree();
            RefreshUpdateBanner();
        }

        private void OnUpdateChanged(object sender, EventArgs e)
        {
            if (_closed) return;
            RefreshUpdateBanner();
        }

        private void RefreshUpdateBanner()
        {
            var manifest = _updates.Manifest;
            if (manifest == null || _updates.State == UpdateState.None)
            {
                UpdateBanner.Visibility = Visibility.Collapsed;
                return;
            }

            var version = manifest.VersionText;
            UpdateBanner.Visibility = Visibility.Visible;
            UpdateButton.Visibility = _updates.State == UpdateState.Scheduled ? Visibility.Collapsed : Visibility.Visible;
            UpdateButton.IsEnabled = _updates.State == UpdateState.Available || _updates.State == UpdateState.Failed;
            UpdateMessage.Text = _updates.State switch
            {
                UpdateState.Downloading => "Descargando y comprobando la versión " + version + "...",
                UpdateState.Scheduled => "La versión " + version + " se instalará al cerrar Solid Edge.",
                UpdateState.Failed => "No se pudo preparar la versión " + version + ": " + _updates.FailureMessage +
                    " Puede descargarla desde «Novedades».",
                _ => "Hay una versión nueva: " + version + ".",
            };
        }

        private void UpdateButton_Click(object sender, RoutedEventArgs e)
        {
            _updates.StartUpdate();
        }

        private void UpdateNotesLink_Click(object sender, RoutedEventArgs e)
        {
            var manifest = _updates.Manifest;
            if (manifest == null) return;
            try
            {
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    UpdateClient.ReleasePageUri(manifest).ToString()) { UseShellExecute = true }))
                {
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                ErrorStatus = "No se pudo abrir el navegador: " + UpdateClient.ReleasePageUri(manifest);
            }
        }

        /// <summary>Texto de estado informativo; se anuncia a los lectores de pantalla.</summary>
        private string Status
        {
            set => ShowStatus(value, isError: false);
        }

        /// <summary>Texto de estado de un fallo: se marca con un icono además de anunciarse.</summary>
        private string ErrorStatus
        {
            set => ShowStatus(value, isError: true);
        }

        private void ShowStatus(string text, bool isError)
        {
            StatusText.Text = text;
            StatusIcon.Visibility = isError && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(
                StatusText,
                isError ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            UIElementAutomationPeer.FromElement(StatusText)?
                .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void OnLibraryChanged(object sender, EventArgs e)
        {
            if (_closed) return;
            RootPathBox.Text = _library.RootPath;
            RefreshTree();
            if (_holes.Count > 0) _library.EnsureDiameterIndex();
            if (_awaitingLibrary && !_library.IsLoading)
            {
                _awaitingLibrary = false;
                if (!_busy && _pendingInsertion == null)
                {
                    Status = _library.Items.Count + " archivo(s) .par en la librería.";
                }
            }
            UpdateUiState();
        }

        private void OnDiametersRead(object sender, EventArgs e)
        {
            if (_closed) return;
            RefreshTree();
            if (!_busy && _pendingInsertion == null && _holes.Count > 0)
            {
                var fit = DescribeFit();
                if (fit.Length > 0) Status = fit;
            }
        }

        private void OnLibraryError(string message)
        {
            if (_closed) return;
            _awaitingLibrary = false;
            ErrorStatus = message;
        }

        private void RefreshTree()
        {
            // El árbol empieza plegado y conserva las carpetas que abre el usuario. Un filtro (de
            // texto o por agujero) lo despliega entero, y eso no cuenta como abierto por el usuario.
            // La librería llega vacía mientras se escanea: un árbol vacío no borra lo recordado.
            if (!_treeForceExpanded && LibraryTree.ItemsSource is IReadOnlyList<LibraryTreeNode> previous
                && previous.Count > 0)
            {
                _userExpandedFolders.Clear();
                CaptureExpandedFolders(previous, _userExpandedFolders);
            }
            var group = HoleGroupsList.SelectedItem as HoleGroupItem;
            var onlyFitting = group != null && ShowAllCheckBox.IsChecked != true;
            var forceExpand = onlyFitting || !string.IsNullOrEmpty(_filter);
            // Al quitar el filtro, la carpeta del elemento elegido queda abierta para no ocultarlo.
            var revealSelection = _treeForceExpanded && !forceExpand;
            var root = new LibraryFolderBuilder(string.Empty);
            var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            _fittingCount = 0;
            _unknownDiameterCount = 0;
            _selectedItem = null;
            foreach (var item in _library.Items)
            {
                if (!string.IsNullOrEmpty(_filter) &&
                    item.RelativePath.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var diameter = _library.GetDiameterMm(item);
                var fits = true;
                if (group != null)
                {
                    fits = diameter.HasValue && HoleFit.Fits(group.DiameterMm, diameter.Value);
                    if (!diameter.HasValue) _unknownDiameterCount++;
                    else if (fits) _fittingCount++;
                    if (!fits && onlyFitting) continue;
                }

                var segments = item.RelativePath.Split(separators, StringSplitOptions.RemoveEmptyEntries);
                var isSelected = string.Equals(
                    item.RelativePath,
                    _selectedRelativePath,
                    StringComparison.OrdinalIgnoreCase);
                var folder = root;
                for (var index = 0; index < segments.Length - 1; index++)
                {
                    folder = folder.GetOrAddFolder(segments[index]);
                    if (isSelected && revealSelection) _userExpandedFolders.Add(folder.RelativePath);
                }
                folder.AddItem(item, diameter, !fits);
                if (isSelected) _selectedItem = item;
            }

            LibraryTree.ItemsSource = root.CreateChildren(
                _selectedRelativePath,
                _userExpandedFolders,
                expandAll: forceExpand);
            _treeForceExpanded = forceExpand;
            UpdateUiState();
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
                var current = _library.RootPath;
                if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                {
                    dialog.SelectedPath = current;
                }
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

                // El escaneo corre fuera del hilo de Solid Edge; el árbol cambia al terminar.
                Status = "Leyendo la librería...";
                _awaitingLibrary = true;
                _library.ChangeRoot(dialog.SelectedPath);
            }
        }

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _filter = FilterBox.Text ?? string.Empty;
            _filterTimer.Stop();
            _filterTimer.Start();
        }

        private void LibraryTree_SelectedItemChanged(
            object sender,
            RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is LibraryItemNode itemNode)
            {
                // Solo al elegir otro archivo: reconstruir el árbol no debe borrar un nombre escrito.
                if (!string.Equals(_selectedRelativePath, itemNode.Item.RelativePath, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(TargetNameBox.Text))
                {
                    TargetNameBox.Text = System.IO.Path.GetFileNameWithoutExtension(itemNode.Item.Filename);
                }
                _selectedRelativePath = itemNode.Item.RelativePath;
                _selectedItem = itemNode.Item;
            }
            else if (e.NewValue is CategoryNode)
            {
                _selectedItem = null;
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
            if (!_busy && _pendingInsertion == null && fit.Length > 0) Status = fit;
        }

        private void ClearHolesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;
            ClearHoles();
            Status = "Lista de agujeros vaciada.";
        }

        private void DetectButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;
            if (_locate != null)
            {
                StopLocate();
                Status = DescribeDetectionEnd();
                return;
            }

            try
            {
                // Exige un ensamblaje guardado antes de activar el comando en Solid Edge.
                SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
                var byPart = ScopePartRadio.IsChecked == true;
                _library.InvalidateDiameters();
                StartLocate(byPart ? LocateTarget.Part : LocateTarget.Face, guidedFaces: false);
                Status = byPart
                    ? "Haga clic en las piezas con agujeros. Clic derecho o Intro para terminar."
                    : "Haga clic en una cara de cada agujero; se toman los agujeros de su operación. " +
                      "Clic derecho o Intro para terminar.";
            }
            catch (Exception ex)
            {
                StopLocate();
                ErrorStatus = "No se pudo iniciar la detección: " + ex.Message;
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
                Status = wasGuided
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
                    Status = occupied > 0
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
                _library.EnsureDiameterIndex();
                UpdateUiState();
                var fit = DescribeFit();
                Status = (added == 0
                        ? "Esos agujeros ya estaban en la lista."
                        : added + " agujero(s) añadido(s).") +
                    occupiedNote +
                    (fit.Length > 0 ? " " + fit : string.Empty);
            }
            catch (Exception ex)
            {
                ErrorStatus = "No se detectaron agujeros: " + ex.Message;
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
            if (_library.IsReadingDiameters) return "Leyendo el diámetro del hardware de la librería...";

            var text = _fittingCount + " elemento(s) de la librería encajan en Ø" +
                group.DiameterMm.ToString("0.##") + ".";
            if (_unknownDiameterCount > 0)
            {
                text += " " + _unknownDiameterCount +
                    " no declaran su diámetro (marque «Mostrar toda la librería» para verlos).";
            }
            return text;
        }

        private void LibraryTree_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || !AcceptButton.IsEnabled) return;
            e.Handled = true;
            AcceptButton_Click(sender, e);
        }

        private void LibraryTree_MouseDoubleClick(object sender, RoutedEventArgs e)
        {
            if (AcceptButton.IsEnabled)
            {
                AcceptButton_Click(sender, e);
            }
        }

        private void LibraryTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = null;
            _dragItem = null;
            if (e.ClickCount > 1) return;
            var node = FindLibraryItemNode(e.OriginalSource as DependencyObject);
            if (node == null) return;
            _dragStart = e.GetPosition(LibraryTree);
            _dragItem = node.Item;
        }

        private async void LibraryTree_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            var item = _dragItem;
            var start = _dragStart;
            if (item == null || start == null || _dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragItem = null;
                _dragStart = null;
                return;
            }

            var position = e.GetPosition(LibraryTree);
            if (Math.Abs(position.X - start.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(position.Y - start.Value.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _dragItem = null;
            _dragStart = null;
            await DragHardwareAsync(item);
        }

        /// <summary>
        /// Copia el hardware a <c>Hardware/</c> (con el nombre de «Guardar como») y arrastra esa
        /// copia como archivo: Solid Edge la recibe al soltarla en la ventana del ensamblaje y la
        /// coloca con su propio comando. El add-in no crea ninguna inserción provisional.
        /// </summary>
        private async Task DragHardwareAsync(LibraryItem item)
        {
            if (_busy || _pendingInsertion != null || _closed || _forceClosing) return;

            StopLocate();
            var operationId = Guid.NewGuid().ToString("N");
            var assemblyFullName = "unavailable";
            LocalHardwareCopy? localCopy;
            // Sin SetBusy: deshabilitar el árbol le quitaría el ratón al arrastre en curso.
            _busy = true;
            try
            {
                var identity = SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
                assemblyFullName = identity.FullName;
                localCopy = await CopyToAssemblyAsync(item, operationId, identity);
            }
            catch (Exception ex)
            {
                LogError(operationId, "drag", "Falló la preparación del arrastre.", ex, assemblyFullName, "unavailable");
                ErrorStatus = "No se pudo preparar el arrastre: " + ex.Message;
                return;
            }
            finally
            {
                _busy = false;
                UpdateUiState();
            }
            if (localCopy == null) return;

            var fileName = System.IO.Path.GetFileName(localCopy.LocalPath);
            if (System.Windows.Input.Mouse.LeftButton != MouseButtonState.Pressed)
            {
                Status = fileName + " está listo en Hardware. Vuelva a arrastrarlo hasta la ventana del ensamblaje.";
                return;
            }

            _dragging = true;
            try
            {
                Status = "Suelte " + fileName + " en la ventana del ensamblaje.";
                var data = new DataObject(DataFormats.FileDrop, new[] { localCopy.LocalPath });
                var effect = DragDrop.DoDragDrop(LibraryTree, data, DragDropEffects.Copy | DragDropEffects.Link);
                LogInfo(operationId, "drag", "Arrastre terminado con efecto " + effect + ".", assemblyFullName, localCopy.Sha256);
                Status = effect == DragDropEffects.None
                    ? "Arrastre cancelado; no se insertó nada."
                    : "Solid Edge recibió " + fileName + ". Termine la colocación en Solid Edge.";
            }
            catch (Exception ex)
            {
                LogError(operationId, "drag", "Falló el arrastre.", ex, assemblyFullName, localCopy.Sha256);
                ErrorStatus = "Error al arrastrar: " + ex.Message;
            }
            finally
            {
                _dragging = false;
            }
        }

        private static LibraryItemNode? FindLibraryItemNode(DependencyObject? source)
        {
            var current = source;
            while (current != null)
            {
                if (current is FrameworkElement element && element.DataContext is LibraryItemNode node &&
                    (current is TreeViewItem || current is TextBlock))
                {
                    return node;
                }
                if (current is TreeView) return null;
                current = current is System.Windows.Media.Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private async void AcceptButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;

            var item = GetSelectedLibraryItem();
            var group = HoleGroupsList.SelectedItem as HoleGroupItem;
            if (item == null || group == null)
            {
                Status = "Detecte agujeros y elija un elemento de la librería.";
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
        /// panel se retiró durante la copia; lanza si el ensamblaje activo cambió entretanto.
        /// </summary>
        private async Task<LocalHardwareCopy?> CopyToAssemblyAsync(
            LibraryItem item,
            string operationId,
            AssemblyIdentity identity)
        {
            Status = "Copiando y verificando el archivo de hardware...";
            LogInfo(operationId, "copy", "Comienza la copia local de hardware.", identity.FullName, "unavailable");
            var assemblyDirectory = identity.Directory;
            var targetName = GetTargetFileName(item);
            var localCopy = await Task.Run(() =>
                _localHardwareCache.EnsureLocalCopy(assemblyDirectory, item, targetName));
            LogInfo(operationId, "copy", "Copia local verificada.", identity.FullName, localCopy.Sha256);

            if (_forceClosing || _closed)
            {
                LogInfo(
                    operationId,
                    "copy",
                    "El panel se retiró durante la copia; no se iniciará ninguna operación COM.",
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
            Status = text;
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
                Status = "Esperando la cara cilíndrica del vástago...";
            }
            catch (Exception ex)
            {
                StopLocate();
                ErrorStatus = "No se pudo activar la selección de caras: " + ex.Message +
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
                ErrorStatus = ex.Message;
                return;
            }

            if (faces == null)
            {
                Status = "Vástago seleccionado. Ahora haga clic en la cara plana de asiento.";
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
                Status = "Esperando la cara cilíndrica del vástago...";
            }
            catch (Exception ex)
            {
                StopLocate();
                ErrorStatus = "No se pudo activar la selección de caras: " + ex.Message;
            }
        }

        /// <summary>
        /// Nombre escrito en «Guardar como», validado; null si coincide con el de la librería (se
        /// copia con el nombre original y, si hace falta, con sufijo).
        /// </summary>
        private string? GetTargetFileName(LibraryItem item)
        {
            var text = TargetNameBox.Text?.Trim() ?? string.Empty;
            if (text.Length == 0) return null;
            var normalized = HardwareFileName.Normalize(text);
            return string.Equals(normalized, item.Filename, StringComparison.OrdinalIgnoreCase) ? null : normalized;
        }

        private async void ReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;

            var item = GetSelectedLibraryItem();
            if (item == null)
            {
                Status = "Elija en el árbol el hardware nuevo.";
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

                var result = OccurrenceReplacement.ReplaceSelected(
                    _solidEdgeApp, localCopy.LocalPath, _logger, operationId);
                var newName = System.IO.Path.GetFileName(localCopy.LocalPath);
                if (result.Replaced == 0 && result.Failed == 0)
                {
                    ErrorStatus = "Seleccione en Solid Edge las piezas que quiere reemplazar (piezas directas del ensamblaje).";
                }
                else if (result.Failed > 0 || result.UnsolvedRelations > 0 || result.LostRelations > 0)
                {
                    var text = "Reemplazadas " + result.Replaced + " por " + newName + ".";
                    if (result.Failed > 0) text += " Solid Edge rechazó " + result.Failed + ".";
                    if (result.LostRelations > 0) text += " Se perdieron " + result.LostRelations + " relación(es).";
                    if (result.UnsolvedRelations > 0) text += " " + result.UnsolvedRelations + " relación(es) sin resolver.";
                    ErrorStatus = text + " Revíselas en el PathFinder.";
                }
                else
                {
                    Status = "Reemplazadas " + result.Replaced + " pieza(s) por " + newName + "; relaciones resueltas." +
                        (result.Skipped > 0 ? " Se ignoraron " + result.Skipped + " elemento(s) que no son piezas directas." : string.Empty);
                }
            }
            catch (Exception ex)
            {
                LogError(operationId, "replace", "Falló el reemplazo de hardware.", ex, assemblyFullName, "unavailable");
                ErrorStatus = "Error al reemplazar: " + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void RenameButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;

            var requested = TargetNameBox.Text?.Trim() ?? string.Empty;
            if (requested.Length == 0)
            {
                ErrorStatus = "Escriba el nombre nuevo en «Guardar como» y seleccione en Solid Edge la pieza que quiere renombrar.";
                return;
            }

            StopLocate();
            var operationId = Guid.NewGuid().ToString("N");
            SetBusy(true);
            try
            {
                var result = OccurrenceRename.RenameSelected(_solidEdgeApp, requested, _logger, operationId);
                if (result.Renamed == 0)
                {
                    ErrorStatus = "Seleccione en Solid Edge la pieza de hardware que quiere renombrar (pieza directa del ensamblaje).";
                    return;
                }

                var text = result.OldFileName + " ahora es " + result.NewFileName + " en " + result.Renamed + " pieza(s).";
                if (result.LostRelations > 0 || result.UnsolvedRelations > 0 || result.StillOld > 0)
                {
                    if (result.LostRelations > 0) text += " Se perdieron " + result.LostRelations + " relación(es).";
                    if (result.UnsolvedRelations > 0) text += " " + result.UnsolvedRelations + " relación(es) sin resolver.";
                    if (result.StillOld > 0) text += " " + result.StillOld + " pieza(s) siguen con el nombre anterior.";
                    ErrorStatus = text + " Revíselo en el PathFinder.";
                }
                else
                {
                    Status = text + " Relaciones resueltas. Guarde el ensamblaje; " + result.OldFileName +
                        " sigue en Hardware por si lo usa otro ensamblaje.";
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is InvalidOperationException)
            {
                // Mensajes de validación para el usuario (nombre, carpeta, archivo existente, rechazo de SE).
                LogError(operationId, "rename", "No se renombró el hardware.", ex, "unavailable", "unavailable");
                ErrorStatus = ex.Message;
            }
            catch (Exception ex)
            {
                LogError(operationId, "rename", "Falló el renombrado de hardware.", ex, "unavailable", "unavailable");
                ErrorStatus = "Error al renombrar: " + ex.Message;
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
                Status = "Pieza conservada sin restricciones; el resto de agujeros sigue en la lista.";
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
                    Status = "Colocación cancelada; la pieza provisional se eliminó.";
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
                ErrorStatus = FormatInsertionError("No se pudo cancelar completamente la inserción", ex);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private LibraryItem? GetSelectedLibraryItem()
        {
            if (LibraryTree.SelectedItem is LibraryItemNode fileNode) return fileNode.Item;

            // Con el árbol virtualizado, un elemento seleccionado fuera de la vista no tiene
            // contenedor y el TreeView no lo da por seleccionado hasta que se desplaza hasta él.
            return LibraryTree.SelectedItem == null ? _selectedItem : null;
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
                ErrorStatus = FormatInsertionError(messagePrefix, exception) +
                    " La sesión permanece disponible para reintentar con 'Cancelar'.";
                return;
            }

            DisposePendingInsertion();
            ErrorStatus = FormatInsertionError(messagePrefix, exception);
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
            ReplaceButton.IsEnabled = normalControlsEnabled && item != null;
            RenameButton.IsEnabled = normalControlsEnabled;
            TargetNameBox.IsEnabled = normalControlsEnabled;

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

            var working = _busy || _library.IsLoading || _library.IsReadingDiameters;
            BusyBar.IsIndeterminate = working;
            BusyBar.Visibility = working ? Visibility.Visible : Visibility.Collapsed;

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

        /// <summary>
        /// Libera el panel cuando Solid Edge retira su página o descarga el add-in. No puede
        /// vetarse: la inserción provisional se revierte aquí y, si no se consigue, queda en el log.
        /// </summary>
        public void Shutdown()
        {
            if (_closed) return;

            // Una copia en curso termina en segundo plano y no continúa con operaciones COM.
            _forceClosing = true;
            var pendingInsertion = _pendingInsertion;
            if (pendingInsertion != null)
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
                        "No se pudo completar el rollback de la inserción pendiente al retirar el panel.",
                        ex,
                        pendingInsertion.AssemblyFullName,
                        "unavailable");
                }
                catch (Exception ex)
                {
                    LogError(
                        pendingInsertion.OperationId,
                        "rollback",
                        "Falló el rollback al retirar el panel.",
                        ex,
                        pendingInsertion.AssemblyFullName,
                        "unavailable");
                }
            }

            _closed = true;
            _filterTimer.Stop();
            _library.Changed -= OnLibraryChanged;
            _library.DiametersRead -= OnDiametersRead;
            _library.ErrorReported -= OnLibraryError;
            _updates.Changed -= OnUpdateChanged;
            UnsubscribeApplicationEvents();
            StopLocate();
            AbortBatch();
            DisposePendingInsertion();
            ClearHoles();
            _highlighter.Dispose();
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
                    "No se pudo suscribir BeforeDocumentClose; la captura se liberará al retirar el panel.",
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
                Status = "Se cerró el ensamblaje de la detección; vuelva a detectar los agujeros.";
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
                // El diagnóstico inyectado no puede alterar el flujo del panel.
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
                // El diagnóstico inyectado no puede alterar el flujo del panel.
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

            var context = new Dictionary<string, string>
            {
                ["document"] = assemblyFullName,
                ["hresult"] = exception == null ? "unavailable" : exception.HResult.ToString(),
                ["sha256"] = sha256,
                ["solidEdgeVersion"] = solidEdgeVersion,
            };
            // Diagnóstico que Core adjunta a la excepción (p. ej. qué paso de la copia negó Windows).
            if (exception != null)
            {
                foreach (System.Collections.DictionaryEntry entry in exception.Data)
                {
                    if (entry.Key is string key && entry.Value is string value && !context.ContainsKey(key))
                    {
                        context[key] = value;
                    }
                }
            }
            return context;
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

        /// <summary>Nombre que anuncian los lectores de pantalla para el elemento de la lista.</summary>
        public override string ToString() => Label;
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

        /// <summary>Nombre que anuncian los lectores de pantalla.</summary>
        public abstract string AccessibleName { get; }

        /// <summary>Permite además buscar en el árbol tecleando el nombre.</summary>
        public override string ToString() => AccessibleName;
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
        public override string AccessibleName => Name;
    }

    /// <summary>Nodo hoja del árbol: un archivo .par concreto.</summary>
    public sealed class LibraryItemNode : LibraryTreeNode
    {
        public LibraryItemNode(LibraryItem item, bool isSelected, double? diameterMm, bool isDimmed)
        {
            Item = item;
            ToolTip = item.RelativePath;
            IsSelected = isSelected;
            IsDimmed = isDimmed;

            var culture = System.Globalization.CultureInfo.CurrentCulture;
            Label = diameterMm.HasValue
                ? string.Format(culture, "{0}  ·  Ø{1:0.##}", item.Filename, diameterMm.Value)
                : item.Filename;
            AccessibleName = item.Filename
                + (diameterMm.HasValue
                    ? string.Format(culture, ", diámetro {0:0.##} mm", diameterMm.Value)
                    : string.Empty)
                + (isDimmed ? ", no encaja en el agujero seleccionado" : string.Empty);
        }
        public LibraryItem Item { get; }

        /// <summary>Nombre del archivo y, si se conoce, su diámetro nominal.</summary>
        public string Label { get; }
        public string ToolTip { get; }

        /// <summary>No encaja en el grupo de agujeros seleccionado, o no declara su diámetro.</summary>
        public bool IsDimmed { get; }
        public override string AccessibleName { get; }
    }

    internal sealed class LibraryFolderBuilder
    {
        private readonly Dictionary<string, LibraryFolderBuilder> _folders =
            new Dictionary<string, LibraryFolderBuilder>(StringComparer.OrdinalIgnoreCase);
        private readonly List<(LibraryItem Item, double? DiameterMm, bool IsDimmed)> _items =
            new List<(LibraryItem, double?, bool)>();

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

        public void AddItem(LibraryItem item, double? diameterMm, bool isDimmed)
        {
            _items.Add((item, diameterMm, isDimmed));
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
                .OrderBy(entry => entry.Item.Filename, StringComparer.OrdinalIgnoreCase)
                .Select(entry => new LibraryItemNode(
                    entry.Item,
                    string.Equals(
                        entry.Item.RelativePath,
                        selectedRelativePath,
                        StringComparison.OrdinalIgnoreCase),
                    entry.DiameterMm,
                    entry.IsDimmed)));
            return children;
        }
    }
}
