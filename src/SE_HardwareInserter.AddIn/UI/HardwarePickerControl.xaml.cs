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
using static SE_HardwareInserter.Core.Localization.L10n;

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
        private readonly List<DetectedShaft> _shafts = new List<DetectedShaft>();
        private List<LibraryItem> _pendingShapes = new List<LibraryItem>();
        private bool _classifying;
        private int _classifiedCount;
        private int _classificationTotal;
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
                UpdateState.Downloading => T(
                    $"Downloading and checking version {version}...",
                    $"Descargando y comprobando la versión {version}...",
                    $"Versie {version} wordt gedownload en gecontroleerd...",
                    $"Memuat turun dan menyemak versi {version}..."),
                UpdateState.Scheduled => T(
                    $"Version {version} will be installed when Solid Edge closes.",
                    $"La versión {version} se instalará al cerrar Solid Edge.",
                    $"Versie {version} wordt geïnstalleerd wanneer Solid Edge sluit.",
                    $"Versi {version} akan dipasang apabila Solid Edge ditutup."),
                UpdateState.Failed => T(
                    $"Version {version} could not be prepared: {_updates.FailureMessage} You can download it from “Release notes”.",
                    $"No se pudo preparar la versión {version}: {_updates.FailureMessage} Puede descargarla desde «Novedades».",
                    $"Versie {version} kon niet worden voorbereid: {_updates.FailureMessage} U kunt deze downloaden via „Wat is er nieuw”.",
                    $"Versi {version} tidak dapat disediakan: {_updates.FailureMessage} Anda boleh memuat turunnya daripada “Nota keluaran”."),
                _ => T($"There is a new version: {version}.", $"Hay una versión nueva: {version}.", $"Er is een nieuwe versie: {version}.", $"Terdapat versi baharu: {version}."),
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
                ErrorStatus = T("The browser could not be opened: ", "No se pudo abrir el navegador: ", "De browser kon niet worden geopend: ", "Pelayar tidak dapat dibuka: ") +
                    UpdateClient.ReleasePageUri(manifest);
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
                    Status = T(
                        $"{_library.Items.Count} .par file(s) in the library.",
                        $"{_library.Items.Count} archivo(s) .par en la librería.",
                        $"{_library.Items.Count} .par-bestand(en) in de bibliotheek.",
                        $"{_library.Items.Count} fail .par dalam pustaka.");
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
            var pendingShapes = new List<LibraryItem>();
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
                    // Primero el tamaño, que es barato; la forma (tornillo, o tuerca o arandela) se lee
                    // de la geometría solo de lo que podría entrar, y se guarda para la sesión.
                    var sizeCandidate = !diameter.HasValue
                        || HardwareFit.FitsSize(group.Kind, group.DiameterMm, diameter.Value);
                    var shape = _library.GetShape(item);
                    if (shape == null)
                    {
                        fits = false;
                        if (sizeCandidate) pendingShapes.Add(item);
                    }
                    else
                    {
                        var nominal = diameter ?? shape.NominalMm;
                        fits = nominal.HasValue
                            && HardwareFit.Fits(group.Kind, group.DiameterMm, shape.Kind, nominal.Value);
                        if (shape.Kind == HardwareKind.Unknown && sizeCandidate) _unknownDiameterCount++;
                    }
                    if (fits) _fittingCount++;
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
            _pendingShapes = pendingShapes;
            if (pendingShapes.Count > 0 && !_library.IsReadingDiameters) ScheduleClassification();
            UpdateUiState();
        }

        /// <summary>
        /// Identifica en el hilo de Solid Edge, un archivo cada vez y cediendo el turno entre ellos,
        /// la forma de los candidatos del grupo elegido. Se detiene si empieza una colocación.
        /// </summary>
        private void ScheduleClassification()
        {
            if (_classifying || _closed) return;
            _classifying = true;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var changed = false;
                try
                {
                    var items = _pendingShapes.ToList();
                    _classificationTotal = items.Count;
                    _classifiedCount = 0;
                    foreach (var item in items)
                    {
                        if (_closed || _busy || _pendingInsertion != null) break;
                        if (_library.GetShape(item) == null)
                        {
                            var shape = HardwareShapeReader.Read(_solidEdgeApp, item.FullPath, _library.GetDiameterMm(item));
                            _library.SetShape(item, shape);
                            changed = true;
                        }
                        _classifiedCount++;
                        if (_pendingInsertion == null && !_busy) Status = DescribeFit();
                        await Dispatcher.Yield(DispatcherPriority.Background);
                    }
                }
                catch (Exception ex)
                {
                    LogError(Guid.NewGuid().ToString("N"), "classify", "Falló la identificación de la librería.", ex, "unavailable", "unavailable");
                }
                finally
                {
                    _classifying = false;
                }
                if (_closed || !changed) return;
                RefreshTree();
                if (!_busy && _pendingInsertion == null)
                {
                    var fit = DescribeFit();
                    if (fit.Length > 0) Status = fit;
                }
            }), DispatcherPriority.Background);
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
                Description = T(
                    "Select the root folder of the hardware library (.par)",
                    "Seleccione la carpeta raíz de la librería de hardware (.par)",
                    "Selecteer de hoofdmap van de hardwarebibliotheek (.par)",
                    "Pilih folder akar pustaka perkakasan (.par)"),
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
                Status = T("Reading the library...", "Leyendo la librería...", "Bibliotheek wordt gelezen...", "Membaca pustaka...");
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
            Status = T("Hole list cleared.", "Lista de agujeros vaciada.", "Lijst met gaten gewist.", "Senarai lubang dikosongkan.");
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
                _library.InvalidateDiameters();
                StartLocate(LocateTarget.Face, guidedFaces: false);
                Status = T(
                    "Click in Solid Edge. Right-click or press Enter to finish.",
                    "Haga clic en Solid Edge. Clic derecho o Intro para terminar.",
                    "Klik in Solid Edge. Klik met de rechtermuisknop of druk op Enter om te voltooien.",
                    "Klik dalam Solid Edge. Klik kanan atau tekan Enter untuk selesai.");
            }
            catch (Exception ex)
            {
                StopLocate();
                ErrorStatus = T("Detection could not be started: ", "No se pudo iniciar la detección: ", "De detectie kon niet worden gestart: ", "Pengesanan tidak dapat dimulakan: ") + ex.Message;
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
                    ? T(
                        "Face selection interrupted. Click “Select faces” to continue, or “Cancel”.",
                        "Selección de caras interrumpida. Pulse «Seleccionar caras» para continuar, o «Cancelar».",
                        "Vlakselectie onderbroken. Klik op „Vlakken selecteren” om verder te gaan, of op „Annuleren”.",
                        "Pemilihan muka terganggu. Klik “Pilih muka” untuk meneruskan, atau “Batal”.")
                    : DescribeDetectionEnd();
            }));
        }

        private string DescribeDetectionEnd()
        {
            if (_holes.Count == 0 && _shafts.Count == 0) return T("Selection finished with nothing to place on.", "Selección terminada sin nada donde colocar.", "Selectie voltooid zonder iets om op te plaatsen.", "Pemilihan selesai tanpa apa-apa untuk diletakkan.");
            var fit = DescribeFit();
            return T(
                    $"Selection finished: {_holes.Count} hole(s), {_shafts.Count} shaft(s). Choose the hardware and click “Place”.",
                    $"Selección terminada: {_holes.Count} agujero(s), {_shafts.Count} vástago(s). Elija el hardware y pulse «Colocar».",
                    $"Selectie voltooid: {_holes.Count} gat(en), {_shafts.Count} schacht(en). Kies de hardware en klik op „Plaatsen”.",
                    $"Pemilihan selesai: {_holes.Count} lubang, {_shafts.Count} batang. Pilih perkakasan dan klik “Letak”.") +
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

                var detection = _solidEdgeHelper.DetectTargets(_solidEdgeApp, located);
                if (detection.Shaft != null)
                {
                    AddShaft(detection.Shaft);
                    return;
                }
                var found = detection.Holes;
                var occupied = detection.OccupiedCount;
                var occupiedNote = occupied > 0
                    ? T(
                        $" {occupied} hole(s) skipped because they already have hardware.",
                        $" {occupied} agujero(s) omitido(s) porque ya tienen hardware.",
                        $" {occupied} gat(en) overgeslagen omdat er al hardware in zit.",
                        $" {occupied} lubang dilangkau kerana sudah mempunyai perkakasan.")
                    : string.Empty;
                if (found.Count == 0)
                {
                    Status = occupied > 0
                        ? T(
                            $"All those holes ({occupied}) already have hardware placed.",
                            $"Todos esos agujeros ({occupied}) ya tienen hardware colocado.",
                            $"In al die gaten ({occupied}) is al hardware geplaatst.",
                            $"Semua lubang itu ({occupied}) sudah mempunyai perkakasan.")
                        : T(
                            "No holes there. Click the wall of a hole, another face of a part (all its holes) or the shank of a bolt.",
                            "Ahí no hay agujeros. Haga clic en la pared de un agujero, en otra cara de una pieza (todos sus agujeros) o en el vástago de un tornillo.",
                            "Daar zijn geen gaten. Klik op de wand van een gat, op een ander vlak van een onderdeel (al zijn gaten) of op de schacht van een bout.",
                            "Tiada lubang di situ. Klik pada dinding lubang, muka lain sesuatu bahagian (semua lubangnya) atau batang bolt.");
                    return;
                }

                if (!IsSameAssembly(found[0].AssemblyFullName)) ClearHoles();

                var added = 0;
                var firstGroup = HoleGroupItem.KeyFor(found[0].FitKind, found[0].FitDiameterMm);
                foreach (var hole in found)
                {
                    // El mismo agujero, o la misma pila de piezas detectada desde otra pieza.
                    if (_holes.Any(existing => existing.StackKeys.Contains(hole.Key) || hole.StackKeys.Contains(existing.Key)))
                    {
                        hole.Dispose();
                    }
                    else
                    {
                        _holes.Add(hole);
                        added++;
                    }
                }

                RefreshHoleGroups(firstGroup);
                _library.EnsureDiameterIndex();
                UpdateUiState();
                var fit = DescribeFit();
                Status = (added == 0
                        ? T("Those holes were already in the list.", "Esos agujeros ya estaban en la lista.", "Die gaten stonden al in de lijst.", "Lubang-lubang itu sudah ada dalam senarai.")
                        : T($"{added} hole(s) added.", $"{added} agujero(s) añadido(s).", $"{added} gat(en) toegevoegd.", $"{added} lubang ditambah.")) +
                    occupiedNote +
                    (fit.Length > 0 ? " " + fit : string.Empty);
            }
            catch (Exception ex)
            {
                ErrorStatus = T("No holes were detected: ", "No se detectaron agujeros: ", "Er zijn geen gaten gedetecteerd: ", "Tiada lubang dikesan: ") + ex.Message;
            }
        }

        private void RefreshHoleGroups(string? preferredKey)
        {
            var previous = (HoleGroupsList.SelectedItem as HoleGroupItem)?.Key;
            var groups = _holes
                .GroupBy(hole => (hole.FitKind, Diameter: Math.Round(hole.FitDiameterMm, 2)))
                .OrderBy(group => group.Key.Diameter)
                .ThenBy(group => group.Key.FitKind)
                .Select(group => new HoleGroupItem(group.Key.FitKind, group.Key.Diameter, group.ToList(), Array.Empty<DetectedShaft>()))
                .Concat(_shafts
                    .GroupBy(shaft => Math.Round(shaft.DiameterMm, 2))
                    .OrderBy(group => group.Key)
                    .Select(group => new HoleGroupItem(FitTargetKind.Shaft, group.Key, Array.Empty<DetectedHole>(), group.ToList())))
                .ToList();
            var wanted = preferredKey ?? previous;

            _refreshingGroups = true;
            try
            {
                HoleGroupsList.ItemsSource = groups;
                HoleGroupsList.SelectedItem =
                    groups.FirstOrDefault(group => wanted != null && group.Key == wanted)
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
            foreach (var shaft in _shafts) shaft.Dispose();
            _shafts.Clear();
            if (!_closed) RefreshHoleGroups(null);
        }

        private bool IsSameAssembly(string assemblyFullName)
        {
            var current = _holes.Select(hole => hole.AssemblyFullName)
                .Concat(_shafts.Select(shaft => shaft.AssemblyFullName))
                .FirstOrDefault();
            return current == null || string.Equals(current, assemblyFullName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Añade un vástago pulsado y lo deja elegido para mostrar sus tuercas y arandelas.</summary>
        private void AddShaft(DetectedShaft shaft)
        {
            if (!IsSameAssembly(shaft.AssemblyFullName)) ClearHoles();
            var key = HoleGroupItem.KeyFor(FitTargetKind.Shaft, shaft.DiameterMm);
            var known = _shafts.Any(existing => existing.Key == shaft.Key);
            if (known) shaft.Dispose();
            else _shafts.Add(shaft);

            RefreshHoleGroups(key);
            _library.EnsureDiameterIndex();
            UpdateUiState();
            var fit = DescribeFit();
            Status = (known
                    ? T("That shaft was already in the list.", "Ese vástago ya estaba en la lista.", "Die schacht stond al in de lijst.", "Batang itu sudah ada dalam senarai.")
                    : T("Shaft added: choose a nut or washer and click “Place”.", "Vástago añadido: elija una tuerca o arandela y pulse «Colocar».", "Schacht toegevoegd: kies een moer of sluitring en klik op „Plaatsen”.", "Batang ditambah: pilih nat atau sesendal dan klik “Letak”.")) +
                (fit.Length > 0 ? " " + fit : string.Empty);
        }

        private string DescribeFit()
        {
            if (!(HoleGroupsList.SelectedItem is HoleGroupItem group)) return string.Empty;
            if (_library.IsReadingDiameters)
            {
                return T(
                    "Reading the diameter of the library hardware...",
                    "Leyendo el diámetro del hardware de la librería...",
                    "De diameter van de hardware in de bibliotheek wordt gelezen...",
                    "Membaca diameter perkakasan dalam pustaka...");
            }

            if (_classifying && _classifiedCount < _classificationTotal)
            {
                return T(
                    $"Identifying the library hardware ({_classifiedCount} of {_classificationTotal})...",
                    $"Identificando el hardware de la librería ({_classifiedCount} de {_classificationTotal})...",
                    $"Hardware in de bibliotheek wordt herkend ({_classifiedCount} van {_classificationTotal})...",
                    $"Mengenal pasti perkakasan pustaka ({_classifiedCount} daripada {_classificationTotal})...");
            }

            var text = group.Kind == FitTargetKind.Shaft
                ? T(
                    $"{_fittingCount} nut(s) or washer(s) fit {group.ShortLabel}.",
                    $"{_fittingCount} tuerca(s) o arandela(s) encajan en {group.ShortLabel}.",
                    $"{_fittingCount} moer(en) of sluitring(en) passen op {group.ShortLabel}.",
                    $"{_fittingCount} nat atau sesendal muat pada {group.ShortLabel}.")
                : T(
                    $"{_fittingCount} bolt(s) fit {group.ShortLabel}.",
                    $"{_fittingCount} tornillo(s) encajan en {group.ShortLabel}.",
                    $"{_fittingCount} bout(en) passen in {group.ShortLabel}.",
                    $"{_fittingCount} bolt muat pada {group.ShortLabel}.");
            if (_unknownDiameterCount > 0)
            {
                text += T(
                    $" {_unknownDiameterCount} could not be identified as a bolt, nut or washer (check “Show the whole library” to see them).",
                    $" {_unknownDiameterCount} no se pudieron identificar como tornillo, tuerca o arandela (marque «Mostrar toda la librería» para verlos).",
                    $" {_unknownDiameterCount} konden niet worden herkend als bout, moer of sluitring (vink „Hele bibliotheek tonen” aan om ze te zien).",
                    $" {_unknownDiameterCount} tidak dapat dikenal pasti sebagai bolt, nat atau sesendal (tandakan “Papar seluruh pustaka” untuk melihatnya).");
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
                ErrorStatus = T("The drag could not be prepared: ", "No se pudo preparar el arrastre: ", "Het slepen kon niet worden voorbereid: ", "Seretan tidak dapat disediakan: ") + ex.Message;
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
                Status = T(
                    $"{fileName} is ready in Hardware. Drag it again to the assembly window.",
                    $"{fileName} está listo en Hardware. Vuelva a arrastrarlo hasta la ventana del ensamblaje.",
                    $"{fileName} staat klaar in Hardware. Sleep het opnieuw naar het venster van de samenstelling.",
                    $"{fileName} sudah sedia dalam Hardware. Seret sekali lagi ke tetingkap pemasangan.");
                return;
            }

            _dragging = true;
            try
            {
                Status = T(
                    $"Drop {fileName} on the assembly window.",
                    $"Suelte {fileName} en la ventana del ensamblaje.",
                    $"Zet {fileName} neer in het venster van de samenstelling.",
                    $"Lepaskan {fileName} pada tetingkap pemasangan.");
                var data = new DataObject(DataFormats.FileDrop, new[] { localCopy.LocalPath });
                var effect = DragDrop.DoDragDrop(LibraryTree, data, DragDropEffects.Copy | DragDropEffects.Link);
                LogInfo(operationId, "drag", "Arrastre terminado con efecto " + effect + ".", assemblyFullName, localCopy.Sha256);
                Status = effect == DragDropEffects.None
                    ? T("Drag canceled; nothing was inserted.", "Arrastre cancelado; no se insertó nada.", "Slepen geannuleerd; er is niets ingevoegd.", "Seretan dibatalkan; tiada apa-apa yang dimasukkan.")
                    : T(
                        $"Solid Edge received {fileName}. Finish the placement in Solid Edge.",
                        $"Solid Edge recibió {fileName}. Termine la colocación en Solid Edge.",
                        $"Solid Edge heeft {fileName} ontvangen. Voltooi de plaatsing in Solid Edge.",
                        $"Solid Edge telah menerima {fileName}. Selesaikan peletakan dalam Solid Edge.");
            }
            catch (Exception ex)
            {
                LogError(operationId, "drag", "Falló el arrastre.", ex, assemblyFullName, localCopy.Sha256);
                ErrorStatus = T("Drag error: ", "Error al arrastrar: ", "Fout bij slepen: ", "Ralat semasa menyeret: ") + ex.Message;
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
                Status = T(
                    "Select holes or shafts and choose a library item.",
                    "Seleccione agujeros o vástagos y elija un elemento de la librería.",
                    "Selecteer gaten of schachten en kies een item uit de bibliotheek.",
                    "Pilih lubang atau batang dan pilih item daripada pustaka.");
                return;
            }

            StopLocate();
            if (group.Kind == FitTargetKind.Shaft)
            {
                await PlaceOnShaftsAsync(item, group);
                return;
            }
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
                HandlePendingInsertionFailure(ex, PlacementErrorPrefix, assemblyFullName, "unavailable");
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>
        /// Coloca la tuerca o arandela elegida en cada vástago del grupo, contra la cara libre por
        /// donde sale. Los vástagos se quedan en la lista: una arandela se coloca antes que la tuerca.
        /// </summary>
        private async Task PlaceOnShaftsAsync(LibraryItem item, HoleGroupItem group)
        {
            var operationId = Guid.NewGuid().ToString("N");
            var assemblyFullName = "unavailable";
            var placed = 0;
            var failures = new List<string>();
            SetBusy(true);
            try
            {
                var identity = SolidEdgeHelper.GetActiveAssemblyIdentity(_solidEdgeApp);
                assemblyFullName = identity.FullName;
                var localCopy = await CopyToAssemblyAsync(item, operationId, identity);
                if (localCopy == null) return;

                _highlighter.Clear();
                foreach (var shaft in group.Shafts)
                {
                    CapturedHoleGeometry? capture = null;
                    InsertionSession? session = null;
                    try
                    {
                        capture = _solidEdgeHelper.CreateShaftCapture(_solidEdgeApp, shaft, FlipSideCheckBox.IsChecked == true);
                        session = _solidEdgeHelper.BeginInsertion(
                            _solidEdgeApp,
                            localCopy.LocalPath,
                            Guid.NewGuid().ToString("N"),
                            new RingGeometryResolver());
                        var resolution = session.TryApplyAutomaticConstraints(capture);
                        if (resolution == AutomaticResolution.Resolved)
                        {
                            placed++;
                        }
                        else
                        {
                            failures.Add(session.LastAutomaticResolutionMessage);
                            session.Rollback();
                        }
                    }
                    catch (Exception ex)
                    {
                        LogError(operationId, "insert", "Falló la colocación en un vástago.", ex, assemblyFullName, localCopy.Sha256);
                        failures.Add(ex is InsertionOperationException operation && operation.InnerException != null
                            ? operation.InnerException.Message
                            : ex.Message);
                    }
                    finally
                    {
                        session?.Dispose();
                        capture?.Dispose();
                    }
                }

                var text = T(
                    $"Placed {placed} of {group.Shafts.Count}: {item.Filename}.",
                    $"Colocados {placed} de {group.Shafts.Count}: {item.Filename}.",
                    $"{placed} van {group.Shafts.Count} geplaatst: {item.Filename}.",
                    $"{placed} daripada {group.Shafts.Count} diletakkan: {item.Filename}.");
                if (failures.Count > 0)
                {
                    text += T(
                        $" {failures.Count} failed: {failures[0]}",
                        $" {failures.Count} con error: {failures[0]}",
                        $" {failures.Count} mislukt: {failures[0]}",
                        $" {failures.Count} gagal: {failures[0]}");
                }
                Status = text;
            }
            catch (Exception ex)
            {
                LogError(operationId, "insert", "Falló la colocación de hardware.", ex, assemblyFullName, "unavailable");
                ErrorStatus = PlacementErrorPrefix + ": " + ex.Message;
            }
            finally
            {
                SetBusy(false);
                UpdateHighlight();
            }
        }

        private static string PlacementErrorPrefix => T("Placement error", "Error al colocar", "Fout bij plaatsen", "Ralat peletakan");

        /// <summary>
        /// Copia el hardware junto al ensamblaje fuera del hilo de Solid Edge. Devuelve null si la
        /// panel se retiró durante la copia; lanza si el ensamblaje activo cambió entretanto.
        /// </summary>
        private async Task<LocalHardwareCopy?> CopyToAssemblyAsync(
            LibraryItem item,
            string operationId,
            AssemblyIdentity identity)
        {
            Status = T(
                "Copying and verifying the hardware file...",
                "Copiando y verificando el archivo de hardware...",
                "Het hardwarebestand wordt gekopieerd en gecontroleerd...",
                "Menyalin dan mengesahkan fail perkakasan...");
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
                throw new InvalidOperationException(T(
                    "The active assembly changed during the copy. Nothing was inserted; try again in the current assembly.",
                    "El ensamblaje activo cambió durante la copia. No se insertó ningún elemento; vuelva a intentarlo en el ensamblaje actual.",
                    "De actieve samenstelling is tijdens het kopiëren gewijzigd. Er is niets ingevoegd; probeer het opnieuw in de huidige samenstelling.",
                    "Pemasangan aktif berubah semasa penyalinan. Tiada apa-apa yang dimasukkan; cuba lagi dalam pemasangan semasa."));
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
                        HandlePendingInsertionFailure(ex, PlacementErrorPrefix, batch.AssemblyFullName, batch.Sha256);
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

            var text = T(
                $"Placed {batch.Placed} of {batch.Total}: {batch.Item.Filename}.",
                $"Colocados {batch.Placed} de {batch.Total}: {batch.Item.Filename}.",
                $"{batch.Placed} van {batch.Total} geplaatst: {batch.Item.Filename}.",
                $"{batch.Placed} daripada {batch.Total} diletakkan: {batch.Item.Filename}.");
            if (batch.WithoutSupport > 0)
            {
                text += T(
                    $" {batch.WithoutSupport} without a flat support face (not placed).",
                    $" {batch.WithoutSupport} sin cara plana de apoyo (no se colocan).",
                    $" {batch.WithoutSupport} zonder vlak steunvlak (niet geplaatst).",
                    $" {batch.WithoutSupport} tanpa muka sokongan rata (tidak diletakkan).");
            }
            if (batch.Failures.Count > 0)
            {
                text += T(
                    $" {batch.Failures.Count} failed: {batch.Failures[0]}",
                    $" {batch.Failures.Count} con error: {batch.Failures[0]}",
                    $" {batch.Failures.Count} mislukt: {batch.Failures[0]}",
                    $" {batch.Failures.Count} gagal: {batch.Failures[0]}");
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
                ? T("The geometry of this hardware is ambiguous.", "La geometría de este hardware es ambigua.", "De geometrie van deze hardware is dubbelzinnig.", "Geometri perkakasan ini tidak jelas.")
                : T(
                    "The shank and the seat of this hardware were not recognized.",
                    "No se reconocieron el vástago y el asiento de este hardware.",
                    "De schacht en het zitvlak van deze hardware zijn niet herkend.",
                    "Batang dan dudukan perkakasan ini tidak dikenali.");
            GuidedInstructionsText.Text =
                reason + (string.IsNullOrWhiteSpace(details) ? string.Empty : " " + details) +
                T(
                    " In Solid Edge, click the cylindrical face of the shank and then the flat seat face " +
                    "of the part just inserted. The same faces will be used for the remaining holes.",
                    " Haga clic en Solid Edge sobre la cara cilíndrica del vástago y después sobre la cara " +
                    "plana de asiento de la pieza recién insertada. Se usarán las mismas caras en el resto de agujeros.",
                    " Klik in Solid Edge op het cilindrische vlak van de schacht en daarna op het vlakke zitvlak " +
                    "van het zojuist ingevoegde onderdeel. Dezelfde vlakken worden gebruikt voor de overige gaten.",
                    " Dalam Solid Edge, klik muka silinder batang dan kemudian muka dudukan yang rata " +
                    "pada bahagian yang baru dimasukkan. Muka yang sama akan digunakan untuk lubang yang selebihnya.");
            try
            {
                StartLocate(LocateTarget.Face, guidedFaces: true);
                Status = WaitingForShankText;
            }
            catch (Exception ex)
            {
                StopLocate();
                ErrorStatus = FaceSelectionFailedPrefix + ex.Message +
                    T(" Click “Select faces” to retry.", " Pulse «Seleccionar caras» para reintentar.", " Klik op „Vlakken selecteren” om het opnieuw te proberen.", " Klik “Pilih muka” untuk mencuba lagi.");
            }
        }

        private static string WaitingForShankText => T(
            "Waiting for the cylindrical face of the shank...",
            "Esperando la cara cilíndrica del vástago...",
            "Wachten op het cilindrische vlak van de schacht...",
            "Menunggu muka silinder batang...");

        private static string FaceSelectionFailedPrefix => T(
            "Face selection could not be started: ",
            "No se pudo activar la selección de caras: ",
            "De vlakselectie kon niet worden gestart: ",
            "Pemilihan muka tidak dapat dimulakan: ");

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
                Status = T(
                    "Shank selected. Now click the flat seat face.",
                    "Vástago seleccionado. Ahora haga clic en la cara plana de asiento.",
                    "Schacht geselecteerd. Klik nu op het vlakke zitvlak.",
                    "Batang dipilih. Sekarang klik muka dudukan yang rata.");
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
                    T("The relationships could not be applied", "No se pudieron aplicar las restricciones", "De relaties konden niet worden toegepast", "Hubungan tidak dapat digunakan"),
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
                Status = WaitingForShankText;
            }
            catch (Exception ex)
            {
                StopLocate();
                ErrorStatus = FaceSelectionFailedPrefix + ex.Message;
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
                Status = T("Choose the new hardware in the tree.", "Elija en el árbol el hardware nuevo.", "Kies de nieuwe hardware in de boom.", "Pilih perkakasan baharu dalam pepohon.");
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
                    ErrorStatus = T(
                        "In Solid Edge, select the parts to replace (parts placed directly in the assembly).",
                        "Seleccione en Solid Edge las piezas que quiere reemplazar (piezas directas del ensamblaje).",
                        "Selecteer in Solid Edge de onderdelen die u wilt vervangen (onderdelen die rechtstreeks in de samenstelling staan).",
                        "Dalam Solid Edge, pilih bahagian yang hendak diganti (bahagian yang diletakkan terus dalam pemasangan).");
                }
                else if (result.Failed > 0 || result.UnsolvedRelations > 0 || result.LostRelations > 0)
                {
                    var text = T(
                        $"Replaced {result.Replaced} with {newName}.",
                        $"Reemplazadas {result.Replaced} por {newName}.",
                        $"{result.Replaced} vervangen door {newName}.",
                        $"{result.Replaced} diganti dengan {newName}.");
                    if (result.Failed > 0)
                    {
                        text += T($" Solid Edge rejected {result.Failed}.", $" Solid Edge rechazó {result.Failed}.", $" Solid Edge heeft er {result.Failed} geweigerd.", $" Solid Edge menolak {result.Failed}.");
                    }
                    if (result.LostRelations > 0) text += LostRelationsText(result.LostRelations);
                    if (result.UnsolvedRelations > 0) text += UnsolvedRelationsText(result.UnsolvedRelations);
                    ErrorStatus = text + T(" Check them in PathFinder.", " Revíselas en el PathFinder.", " Controleer ze in PathFinder.", " Semaknya dalam PathFinder.");
                }
                else
                {
                    Status = T(
                            $"Replaced {result.Replaced} part(s) with {newName}; relationships solved.",
                            $"Reemplazadas {result.Replaced} pieza(s) por {newName}; relaciones resueltas.",
                            $"{result.Replaced} onderdeel/onderdelen vervangen door {newName}; relaties opgelost.",
                            $"{result.Replaced} bahagian diganti dengan {newName}; hubungan diselesaikan.") +
                        (result.Skipped > 0
                            ? T(
                                $" {result.Skipped} item(s) that are not direct parts were ignored.",
                                $" Se ignoraron {result.Skipped} elemento(s) que no son piezas directas.",
                                $" {result.Skipped} item(s) die geen rechtstreekse onderdelen zijn, zijn genegeerd.",
                                $" {result.Skipped} item yang bukan bahagian langsung telah diabaikan.")
                            : string.Empty);
                }
            }
            catch (Exception ex)
            {
                LogError(operationId, "replace", "Falló el reemplazo de hardware.", ex, assemblyFullName, "unavailable");
                ErrorStatus = T("Replace error: ", "Error al reemplazar: ", "Fout bij vervangen: ", "Ralat semasa menggantikan: ") + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        private static string LostRelationsText(int count) => T(
            $" {count} relationship(s) were lost.",
            $" Se perdieron {count} relación(es).",
            $" {count} relatie(s) zijn verloren gegaan.",
            $" {count} hubungan telah hilang.");

        private static string UnsolvedRelationsText(int count) => T(
            $" {count} relationship(s) unsolved.",
            $" {count} relación(es) sin resolver.",
            $" {count} relatie(s) niet opgelost.",
            $" {count} hubungan tidak diselesaikan.");

        private void RenameButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _pendingInsertion != null) return;

            var requested = TargetNameBox.Text?.Trim() ?? string.Empty;
            if (requested.Length == 0)
            {
                ErrorStatus = T(
                    "Type the new name in “Save as” and select in Solid Edge the part to rename.",
                    "Escriba el nombre nuevo en «Guardar como» y seleccione en Solid Edge la pieza que quiere renombrar.",
                    "Typ de nieuwe naam bij „Opslaan als” en selecteer in Solid Edge het onderdeel dat u wilt hernoemen.",
                    "Taip nama baharu dalam “Simpan sebagai” dan pilih dalam Solid Edge bahagian yang hendak dinamakan semula.");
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
                    ErrorStatus = T(
                        "In Solid Edge, select the hardware part to rename (a part placed directly in the assembly).",
                        "Seleccione en Solid Edge la pieza de hardware que quiere renombrar (pieza directa del ensamblaje).",
                        "Selecteer in Solid Edge het hardwareonderdeel dat u wilt hernoemen (een onderdeel dat rechtstreeks in de samenstelling staat).",
                        "Dalam Solid Edge, pilih bahagian perkakasan yang hendak dinamakan semula (bahagian yang diletakkan terus dalam pemasangan).");
                    return;
                }

                var text = T(
                    $"{result.OldFileName} is now {result.NewFileName} in {result.Renamed} part(s).",
                    $"{result.OldFileName} ahora es {result.NewFileName} en {result.Renamed} pieza(s).",
                    $"{result.OldFileName} heet nu {result.NewFileName} in {result.Renamed} onderdeel/onderdelen.",
                    $"{result.OldFileName} kini {result.NewFileName} dalam {result.Renamed} bahagian.");
                if (result.LostRelations > 0 || result.UnsolvedRelations > 0 || result.StillOld > 0)
                {
                    if (result.LostRelations > 0) text += LostRelationsText(result.LostRelations);
                    if (result.UnsolvedRelations > 0) text += UnsolvedRelationsText(result.UnsolvedRelations);
                    if (result.StillOld > 0)
                    {
                        text += T(
                            $" {result.StillOld} part(s) still have the previous name.",
                            $" {result.StillOld} pieza(s) siguen con el nombre anterior.",
                            $" {result.StillOld} onderdeel/onderdelen hebben nog de vorige naam.",
                            $" {result.StillOld} bahagian masih menggunakan nama sebelumnya.");
                    }
                    ErrorStatus = text + T(" Check it in PathFinder.", " Revíselo en el PathFinder.", " Controleer het in PathFinder.", " Semaknya dalam PathFinder.");
                }
                else
                {
                    Status = text + T(
                        $" Relationships solved. Save the assembly; {result.OldFileName} stays in Hardware in case another assembly uses it.",
                        $" Relaciones resueltas. Guarde el ensamblaje; {result.OldFileName} sigue en Hardware por si lo usa otro ensamblaje.",
                        $" Relaties opgelost. Sla de samenstelling op; {result.OldFileName} blijft in Hardware voor het geval een andere samenstelling het gebruikt.",
                        $" Hubungan diselesaikan. Simpan pemasangan; {result.OldFileName} kekal dalam Hardware sekiranya pemasangan lain menggunakannya.");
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
                ErrorStatus = T("Rename error: ", "Error al renombrar: ", "Fout bij hernoemen: ", "Ralat semasa menamakan semula: ") + ex.Message;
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
                Status = T(
                    "Part kept without relationships; the remaining holes stay in the list.",
                    "Pieza conservada sin restricciones; el resto de agujeros sigue en la lista.",
                    "Onderdeel behouden zonder relaties; de overige gaten blijven in de lijst.",
                    "Bahagian dikekalkan tanpa hubungan; lubang yang selebihnya kekal dalam senarai.");
            }
            catch (Exception ex)
            {
                AbortBatch();
                HandlePendingInsertionFailure(
                    ex,
                    T("The free insertion could not be kept", "No se pudo conservar la inserción libre", "De vrije invoeging kon niet worden behouden", "Pemasukan bebas tidak dapat dikekalkan"),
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
                    Status = T(
                        "Placement canceled; the temporary part was removed.",
                        "Colocación cancelada; la pieza provisional se eliminó.",
                        "Plaatsing geannuleerd; het tijdelijke onderdeel is verwijderd.",
                        "Peletakan dibatalkan; bahagian sementara telah dialih keluar.");
                }
            }
            catch (Exception ex)
            {
                _pendingCleanupOnly = true;
                AbortBatch();
                GuidedInstructionsText.Text = T(
                    "The temporary occurrence could not be removed. Click “Cancel” to retry " +
                    "or delete it by hand in Solid Edge before closing.",
                    "La occurrence provisional no pudo eliminarse. Pulse «Cancelar» para reintentar " +
                    "o elimínela manualmente en Solid Edge antes de cerrar.",
                    "De tijdelijke occurrence kon niet worden verwijderd. Klik op „Annuleren” om het opnieuw te proberen " +
                    "of verwijder deze handmatig in Solid Edge voordat u afsluit.",
                    "Occurrence sementara tidak dapat dialih keluar. Klik “Batal” untuk mencuba lagi " +
                    "atau padamkannya secara manual dalam Solid Edge sebelum menutup.");
                LogError(
                    pendingInsertion.OperationId,
                    "rollback-incomplete",
                    "La cancelación dejó una inserción pendiente para reintento o limpieza manual.",
                    ex,
                    pendingInsertion.AssemblyFullName,
                    "unavailable");
                ErrorStatus = FormatInsertionError(
                    T(
                        "The insertion could not be fully canceled",
                        "No se pudo cancelar completamente la inserción",
                        "De invoeging kon niet volledig worden geannuleerd",
                        "Pemasukan tidak dapat dibatalkan sepenuhnya"),
                    ex);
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
                GuidedInstructionsText.Text = T(
                    "The temporary occurrence is still in the assembly. Click “Cancel” to retry " +
                    "the cleanup or delete it by hand in Solid Edge.",
                    "La occurrence provisional sigue en el ensamblaje. Pulse «Cancelar» para reintentar " +
                    "la limpieza o elimínela manualmente en Solid Edge.",
                    "De tijdelijke occurrence staat nog in de samenstelling. Klik op „Annuleren” om het opruimen opnieuw " +
                    "te proberen of verwijder deze handmatig in Solid Edge.",
                    "Occurrence sementara masih ada dalam pemasangan. Klik “Batal” untuk mencuba pembersihan " +
                    "sekali lagi atau padamkannya secara manual dalam Solid Edge.");
                LogError(
                    pendingInsertion.OperationId,
                    "cleanup-incomplete",
                    "La occurrence provisional permanece tras un fallo; se conserva la sesión para reintentar el rollback.",
                    exception,
                    assemblyFullName,
                    sha256);
                ErrorStatus = FormatInsertionError(messagePrefix, exception) + T(
                    " The session stays available to retry with “Cancel”.",
                    " La sesión permanece disponible para reintentar con «Cancelar».",
                    " De sessie blijft beschikbaar om het opnieuw te proberen met „Annuleren”.",
                    " Sesi kekal tersedia untuk mencuba lagi dengan “Batal”.");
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
            DetectButton.Content = detecting
                ? T("Finish selection", "Terminar selección", "Selectie voltooien", "Selesaikan pemilihan")
                : T("Select holes or shafts", "Seleccionar agujeros o vástagos", "Gaten of schachten selecteren", "Pilih lubang atau batang");
            HoleGroupsList.IsEnabled = normalControlsEnabled;
            FlipSideCheckBox.IsEnabled = normalControlsEnabled;
            ClearHolesButton.IsEnabled = normalControlsEnabled && (_holes.Count > 0 || _shafts.Count > 0);
            AcceptButton.Content = group == null
                ? T("Place", "Colocar", "Plaatsen", "Letak")
                : group.Kind == FitTargetKind.Shaft
                    ? T($"Place on {group.ConstrainableCount} shaft(s)", $"Colocar en {group.ConstrainableCount} vástago(s)", $"Plaatsen op {group.ConstrainableCount} schacht(en)", $"Letak pada {group.ConstrainableCount} batang")
                    : T($"Place in {group.ConstrainableCount} hole(s)", $"Colocar en {group.ConstrainableCount} agujero(s)", $"Plaatsen in {group.ConstrainableCount} gat(en)", $"Letak dalam {group.ConstrainableCount} lubang");
            AcceptButton.IsEnabled = normalControlsEnabled
                && item != null
                && group != null
                && group.ConstrainableCount > 0;
            ReplaceButton.IsEnabled = normalControlsEnabled && item != null;
            RenameButton.IsEnabled = normalControlsEnabled;
            TargetNameBox.IsEnabled = normalControlsEnabled;

            if (group == null)
            {
                SelectionInfo.Text = T(
                    "Select holes or shafts in Solid Edge to place with relationships.",
                    "Seleccione agujeros o vástagos en Solid Edge para colocar con restricciones.",
                    "Selecteer gaten of schachten in Solid Edge om met relaties te plaatsen.",
                    "Pilih lubang atau batang dalam Solid Edge untuk meletakkan dengan hubungan.");
            }
            else if (item == null)
            {
                SelectionInfo.Text = T(
                    $"Choose in the tree what to place in {group.ShortLabel}.",
                    $"Elija en el árbol qué colocar en {group.ShortLabel}.",
                    $"Kies in de boom wat u in {group.ShortLabel} wilt plaatsen.",
                    $"Pilih dalam pepohon apa yang hendak diletakkan dalam {group.ShortLabel}.");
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
                return prefix + ": " + originalMessage + T(
                    " The cleanup was left incomplete; check the assembly and delete any temporary item.",
                    " La limpieza quedó incompleta; revise y elimine cualquier elemento provisional del ensamblaje.",
                    " Het opruimen is onvolledig gebleven; controleer de samenstelling en verwijder eventuele tijdelijke items.",
                    " Pembersihan tidak lengkap; semak pemasangan dan padamkan sebarang item sementara.");
            }
            if (exception is InsertionRollbackException)
            {
                return prefix + ": " + exception.Message + T(
                    " Check the assembly and delete any temporary item that remains.",
                    " Revise y elimine cualquier elemento provisional que permanezca en el ensamblaje.",
                    " Controleer de samenstelling en verwijder eventuele tijdelijke items die zijn achtergebleven.",
                    " Semak pemasangan dan padamkan sebarang item sementara yang masih ada.");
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
                var affectsHoles = (_holes.Count > 0 || _shafts.Count > 0)
                    && theDocument is SolidEdgeAssembly.AssemblyDocument assembly
                    && IsSameAssembly(assembly.FullName);
                if (!affectsPending && !affectsHoles) return;

                StopLocate();
                AbortBatch();
                DisposePendingInsertion();
                ClearHoles();
                Status = T(
                    "The assembly of the detection was closed; detect the holes again.",
                    "Se cerró el ensamblaje de la detección; vuelva a detectar los agujeros.",
                    "De samenstelling van de detectie is gesloten; detecteer de gaten opnieuw.",
                    "Pemasangan pengesanan telah ditutup; kesan lubang sekali lagi.");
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

    /// <summary>
    /// Agujeros del mismo tipo y diámetro, o vástagos del mismo diámetro, tal como se ofrecen en la
    /// lista.
    /// </summary>
    public sealed class HoleGroupItem
    {
        public HoleGroupItem(
            FitTargetKind kind,
            double diameterMm,
            IReadOnlyList<DetectedHole> holes,
            IReadOnlyList<DetectedShaft> shafts)
        {
            Kind = kind;
            DiameterMm = diameterMm;
            Key = KeyFor(kind, diameterMm);
            Holes = holes ?? throw new ArgumentNullException(nameof(holes));
            Shafts = shafts ?? throw new ArgumentNullException(nameof(shafts));
            ConstrainableCount = kind == FitTargetKind.Shaft ? shafts.Count : holes.Count(hole => hole.CanBeConstrained);

            var culture = System.Globalization.CultureInfo.CurrentCulture;
            if (kind == FitTargetKind.Shaft)
            {
                ShortLabel = string.Format(
                    culture,
                    T("{0} shaft(s) Ø{1:0.##}", "{0} vástago(s) Ø{1:0.##}", "{0} schacht(en) Ø{1:0.##}", "{0} batang Ø{1:0.##}"),
                    shafts.Count,
                    diameterMm);
                var threaded = shafts.Count(shaft => shaft.IsThreaded);
                Label = string.Format(
                        culture,
                        T("Shaft Ø{0:0.##} mm — {1}", "Vástago Ø{0:0.##} mm — {1}", "Schacht Ø{0:0.##} mm — {1}", "Batang Ø{0:0.##} mm — {1}"),
                        diameterMm,
                        shafts.Count)
                    + (threaded > 0 ? T($" ({threaded} threaded)", $" ({threaded} roscado(s))", $" ({threaded} met schroefdraad)", $" ({threaded} berulir)") : string.Empty);
                return;
            }

            ShortLabel = kind == FitTargetKind.TappedHole
                ? string.Format(
                    culture,
                    T("{0} tapped hole(s) M{1:0.##}", "{0} agujero(s) roscado(s) M{1:0.##}", "{0} schroefdraadgat(en) M{1:0.##}", "{0} lubang berulir M{1:0.##}"),
                    ConstrainableCount,
                    diameterMm)
                : string.Format(
                    culture,
                    T("{0} hole(s) Ø{1:0.##}", "{0} agujero(s) Ø{1:0.##}", "{0} gat(en) Ø{1:0.##}", "{0} lubang Ø{1:0.##}"),
                    ConstrainableCount,
                    diameterMm);
            var details = new List<string>();
            var counterbored = holes.Count(hole => hole.HasCounterbore);
            if (counterbored > 0) details.Add(T($"{counterbored} counterbored", $"{counterbored} con refrentado", $"{counterbored} met cilindrische verzinking", $"{counterbored} dengan lubang benam"));
            var withoutSupport = holes.Count - ConstrainableCount;
            if (withoutSupport > 0)
            {
                details.Add(T(
                    $"{withoutSupport} without a flat support face",
                    $"{withoutSupport} sin cara plana de apoyo",
                    $"{withoutSupport} zonder vlak steunvlak",
                    $"{withoutSupport} tanpa muka sokongan rata"));
            }
            var stacked = holes.Count(hole => hole.IsStacked);
            if (stacked > 0)
            {
                details.Add(T(
                    $"{stacked} through stacked parts",
                    $"{stacked} a través de piezas apiladas",
                    $"{stacked} door gestapelde onderdelen",
                    $"{stacked} melalui bahagian bertindan"));
            }
            Label = (kind == FitTargetKind.TappedHole
                    ? string.Format(
                        culture,
                        T("Tapped hole M{0:0.##} — {1}", "Agujero roscado M{0:0.##} — {1}", "Schroefdraadgat M{0:0.##} — {1}", "Lubang berulir M{0:0.##} — {1}"),
                        diameterMm,
                        holes.Count)
                    : string.Format(
                        culture,
                        T("Hole Ø{0:0.##} mm — {1}", "Agujero Ø{0:0.##} mm — {1}", "Gat Ø{0:0.##} mm — {1}", "Lubang Ø{0:0.##} mm — {1}"),
                        diameterMm,
                        holes.Count))
                + (details.Count > 0 ? " (" + string.Join(", ", details) + ")" : string.Empty);
        }

        /// <summary>Identidad del grupo en la lista: tipo y diámetro.</summary>
        public static string KeyFor(FitTargetKind kind, double diameterMm) =>
            kind + "|" + Math.Round(diameterMm, 2).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        public string Key { get; }

        public FitTargetKind Kind { get; }

        public double DiameterMm { get; }

        public IReadOnlyList<DetectedHole> Holes { get; }

        public IReadOnlyList<DetectedShaft> Shafts { get; }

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
                    ? string.Format(
                        culture,
                        T(", diameter {0:0.##} mm", ", diámetro {0:0.##} mm", ", diameter {0:0.##} mm", ", diameter {0:0.##} mm"),
                        diameterMm.Value)
                    : string.Empty)
                + (isDimmed
                    ? T(", does not fit the selected hole", ", no encaja en el agujero seleccionado", ", past niet in het geselecteerde gat", ", tidak muat pada lubang yang dipilih")
                    : string.Empty);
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
