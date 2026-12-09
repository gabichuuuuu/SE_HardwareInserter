using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Preferences;
using SE_HardwareInserter.SolidEdge;
using SolidEdgeFramework;

namespace SE_HardwareInserter.AddIn.UI
{
    /// <summary>
    /// Mantiene una página acoplable de Solid Edge (EdgeBar) por ensamblaje y aloja en ella un
    /// <see cref="HardwarePickerControl"/>. Las páginas son por documento: la primera se crea al
    /// pulsar el botón de la ribbon y, desde entonces, cada ensamblaje que se activa recibe la suya,
    /// también en las siguientes sesiones (<see cref="Settings.ShowPanel"/>). La librería y los
    /// diámetros leídos se comparten entre todas.
    /// </summary>
    internal sealed class EdgeBarPageHost : IDisposable
    {
        /// <summary>Índice de la página dentro del add-in; solo hay una.</summary>
        private const int PageIndex = 0;
        private const string PageTitle = "Hardware";
        private const string PageTooltip = "Hardware Inserter";

        private const int WsChild = 0x40000000;
        private const int WsVisible = 0x10000000;
        private const int WsClipChildren = 0x02000000;
        private const int WmGetDlgCode = 0x0087;
        private const int DlgcWantArrows = 0x0001;
        private const int DlgcWantTab = 0x0002;
        private const int DlgcWantAllKeys = 0x0004;
        private const int DlgcWantChars = 0x0080;

        private readonly Application _application;
        private readonly SolidEdgeHelper _solidEdgeHelper;
        private readonly IAppLogger _logger;
        private readonly string _operationId;
        private readonly Guid _assemblyEnvironment;
        private readonly string _resourceFilename;
        private readonly ISolidEdgeBarEx2 _edgeBar;
        private readonly Dictionary<IntPtr, Page> _pages = new Dictionary<IntPtr, Page>();
        private readonly System.Windows.Threading.Dispatcher _dispatcher;
        private ISEAddInEdgeBarEvents_Event? _events;
        private ISEApplicationEvents_Event? _applicationEvents;
        private bool _requestedByUser;
        /// <summary>Alguna página se trajo ya al frente en esta sesión de Solid Edge.</summary>
        private bool _shownThisSession;
        private SharedHardwareLibrary? _library;
        private UpdateNotifier? _updates;
        private bool _disposed;

        public EdgeBarPageHost(
            Application application,
            SolidEdgeFramework.AddIn addInInstance,
            SolidEdgeHelper solidEdgeHelper,
            IAppLogger logger,
            string operationId,
            string assemblyEnvironmentCatId)
        {
            _application = application ?? throw new ArgumentNullException(nameof(application));
            _solidEdgeHelper = solidEdgeHelper ?? throw new ArgumentNullException(nameof(solidEdgeHelper));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _operationId = operationId;
            _assemblyEnvironment = Guid.Parse(assemblyEnvironmentCatId);
            _resourceFilename = typeof(EdgeBarPageHost).Assembly.Location;

            var edgeBarEvents = ((ISEAddInEx)addInInstance).AddInEdgeBarEvents;
            _edgeBar = addInInstance as ISolidEdgeBarEx2
                ?? edgeBarEvents as ISolidEdgeBarEx2
                ?? throw new NotSupportedException("Solid Edge no expone ISolidEdgeBarEx2 para este add-in.");

            // Como con AddInEvents, solo admite el cast a la interfaz de eventos.
            _events = (ISEAddInEdgeBarEvents_Event)edgeBarEvents;
            _events.AddPage += OnAddPage;
            _events.RemovePage += OnRemovePage;
            _events.IsPageDisplayable += OnIsPageDisplayable;

            _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _applicationEvents = (ISEApplicationEvents_Event)application.ApplicationEvents;
            _applicationEvents.AfterActiveDocumentChange += OnAfterActiveDocumentChange;

            // Si el usuario ya abrió el panel en una sesión anterior, vuelve sin pulsar el botón:
            // en los ensamblajes que se activen y en el que ya esté activo si el add-in se carga tarde.
            _requestedByUser = LoadShowPanel();
            if (_requestedByUser) QueueActiveAssemblyPage();
        }

        /// <summary>
        /// Trae al frente el panel del ensamblaje activo y lo crea si aún no existe. Solid Edge 2026
        /// no lanza <c>AddPage</c> por su cuenta, así que el panel nace de esta petición.
        /// </summary>
        public void ShowForActiveDocument()
        {
            if (_disposed) return;
            var document = _application.ActiveDocument;
            if (!(document is SolidEdgeAssembly.AssemblyDocument)) return;

            var page = EnsurePage(document, makeActive: true);
            _edgeBar.SetActivePageEx2(document, PageIndex, ToInt32(page.PageHandle), 0);
            page.Control.Focus();
            _shownThisSession = true;

            if (!_requestedByUser)
            {
                _requestedByUser = true;
                SaveShowPanel();
            }
        }

        private bool LoadShowPanel()
        {
            try
            {
                return new SettingsStore().Load().ShowPanel;
            }
            catch (Exception ex)
            {
                _logger.Error(_operationId, "edgebar-settings", "No se pudo leer si el panel debe abrirse solo.", ex);
                return false;
            }
        }

        private void SaveShowPanel()
        {
            try
            {
                new SettingsStore().Update(settings => settings.ShowPanel = true);
            }
            catch (Exception ex)
            {
                // El panel sigue disponible en esta sesión; solo se pierde la reapertura automática.
                _logger.Error(_operationId, "edgebar-settings", "No se pudo guardar que el panel se abra solo.", ex);
            }
        }

        private void OnAddPage(object theDocument)
        {
            try
            {
                if (_disposed || !(theDocument is SolidEdgeAssembly.AssemblyDocument)) return;
                EnsurePage(theDocument, makeActive: false);
            }
            catch (Exception ex)
            {
                // Un callback COM no debe propagar excepciones al host.
                _logger.Error(_operationId, "edgebar-add", "No se pudo crear el panel acoplable.", ex);
            }
        }

        private void OnRemovePage(object theDocument)
        {
            try
            {
                if (theDocument == null) return;
                var key = GetIdentity(theDocument);
                if (!_pages.TryGetValue(key, out var page)) return;
                _pages.Remove(key);
                RemovePage(theDocument, page);
            }
            catch (Exception ex)
            {
                _logger.Error(_operationId, "edgebar-remove", "No se pudo retirar el panel acoplable.", ex);
            }
        }

        private void OnIsPageDisplayable(object theDocument, string EnvironmentCatID, out bool vbIsPageDisplayable)
        {
            // Solo en el entorno de ensamblaje: al editar una pieza en contexto no hay agujeros que detectar.
            vbIsPageDisplayable = Guid.TryParse(EnvironmentCatID, out var environment)
                && environment == _assemblyEnvironment;
        }

        private void OnAfterActiveDocumentChange(object theDocument)
        {
            // Hasta que el usuario pide el panel no se añade nada a sus documentos.
            if (_disposed || !_requestedByUser) return;
            QueueActiveAssemblyPage();
        }

        private void QueueActiveAssemblyPage()
        {
            // La página se crea fuera del callback COM, sobre el documento que siga activo entonces.
            _dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_disposed) return;
                    var document = _application.ActiveDocument;
                    if (!(document is SolidEdgeAssembly.AssemblyDocument)) return;
                    if (_shownThisSession)
                    {
                        EnsurePage(document, makeActive: false);
                        return;
                    }

                    // En una sesión nueva Solid Edge 2026 deja oculta la página añadida sin
                    // activar, aunque exista: la primera se trae al frente una vez. Después se
                    // respeta la pestaña que el usuario elija o que cierre con el aspa.
                    var page = EnsurePage(document, makeActive: true);
                    _edgeBar.SetActivePageEx2(document, PageIndex, ToInt32(page.PageHandle), 0);
                    _shownThisSession = true;
                }
                catch (COMException) when (!HasOpenDocuments())
                {
                    // Se cerró el último documento: ActiveDocument falla y no hay nada que añadir.
                }
                catch (Exception ex)
                {
                    _logger.Error(_operationId, "edgebar-add", "No se pudo crear el panel del ensamblaje activado.", ex);
                }
            }));
        }

        private bool HasOpenDocuments()
        {
            try
            {
                return _application.Documents.Count > 0;
            }
            catch (COMException)
            {
                return false;
            }
        }

        private Page EnsurePage(object document, bool makeActive)
        {
            var key = GetIdentity(document);
            if (_pages.TryGetValue(key, out var existing)) return existing;

            var pageHandle = new IntPtr(_edgeBar.AddPageEx2(
                document,
                _resourceFilename,
                PageIndex,
                NativeResourceIds.EdgeBarPage,
                PageTooltip,
                PageTitle,
                PageTooltip,
                (int)(makeActive
                    ? SolidEdgeConstants.EdgeBarConstant.WANTS_ACCELERATORS
                    : SolidEdgeConstants.EdgeBarConstant.WANTS_ACCELERATORS
                        | SolidEdgeConstants.EdgeBarConstant.DONOT_MAKE_ACTIVE),
                Type.Missing,
                Type.Missing,
                Type.Missing));
            if (pageHandle == IntPtr.Zero)
            {
                throw new InvalidOperationException("Solid Edge no devolvió la ventana de la página acoplable.");
            }

            HardwarePickerControl? control = null;
            HwndSource? source = null;
            var keyboard = new KeyboardFilter();
            try
            {
                _library ??= new SharedHardwareLibrary();
                _updates ??= new UpdateNotifier(_logger);
                control = new HardwarePickerControl(_application, _solidEdgeHelper, _library, _updates, _logger);
                GetClientRect(pageHandle, out var bounds);
                var parameters = new HwndSourceParameters("SE_HardwareInserter")
                {
                    ParentWindow = pageHandle,
                    WindowStyle = WsChild | WsVisible | WsClipChildren,
                    PositionX = 0,
                    PositionY = 0,
                    Width = Math.Max(bounds.Right - bounds.Left, 1),
                    Height = Math.Max(bounds.Bottom - bounds.Top, 1),
                };
                source = new HwndSource(parameters) { RootVisual = control };
                source.AddHook(keyboard.Hook);
            }
            catch
            {
                control?.Shutdown();
                source?.Dispose();
                _edgeBar.RemovePageEx2(document, PageIndex, ToInt32(pageHandle), 0);
                throw;
            }

            var page = new Page(pageHandle, source, control, keyboard);
            _pages.Add(key, page);
            _logger.Info(_operationId, "edgebar-add", "Panel acoplable creado.");
            return page;
        }

        private void RemovePage(object document, Page page)
        {
            page.Control.Shutdown();
            page.Source.RemoveHook(page.Keyboard.Hook);
            page.Source.Dispose();
            _edgeBar.RemovePageEx2(document, PageIndex, ToInt32(page.PageHandle), 0);
            _logger.Info(_operationId, "edgebar-remove", "Panel acoplable retirado.");
        }

        /// <summary>
        /// Identidad COM del documento. Sirve de clave sin retener un RCW del documento, que
        /// impediría a Solid Edge liberarlo al cerrarlo.
        /// </summary>
        private static IntPtr GetIdentity(object comObject)
        {
            var unknown = Marshal.GetIUnknownForObject(comObject);
            Marshal.Release(unknown);
            return unknown;
        }

        private static int ToInt32(IntPtr handle) => unchecked((int)handle.ToInt64());

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var events = _events;
            _events = null;
            if (events != null)
            {
                try
                {
                    events.AddPage -= OnAddPage;
                    events.RemovePage -= OnRemovePage;
                    events.IsPageDisplayable -= OnIsPageDisplayable;
                }
                catch (Exception ex)
                {
                    _logger.Error(_operationId, "edgebar-dispose", "No se pudieron desuscribir los eventos de EdgeBar.", ex);
                }
            }

            var applicationEvents = _applicationEvents;
            _applicationEvents = null;
            if (applicationEvents != null)
            {
                try
                {
                    applicationEvents.AfterActiveDocumentChange -= OnAfterActiveDocumentChange;
                }
                catch (Exception)
                {
                    // Durante la descarga Solid Edge puede haber liberado ya el punto de conexión.
                }
            }

            // Las páginas que queden se retiran localizando su documento entre los abiertos.
            try
            {
                if (_pages.Count > 0)
                {
                    foreach (var document in _application.Documents)
                    {
                        if (document == null || !_pages.TryGetValue(GetIdentity(document), out var page)) continue;
                        _pages.Remove(GetIdentity(document));
                        try
                        {
                            RemovePage(document, page);
                        }
                        catch (Exception ex)
                        {
                            _logger.Error(_operationId, "edgebar-dispose", "No se pudo retirar un panel acoplable.", ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error(_operationId, "edgebar-dispose", "No se pudieron recorrer los documentos abiertos.", ex);
            }

            foreach (var page in _pages.Values)
            {
                try
                {
                    page.Control.Shutdown();
                    page.Source.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Error(_operationId, "edgebar-dispose", "No se pudo liberar un panel acoplable.", ex);
                }
            }
            _pages.Clear();

            _library?.Dispose();
            _library = null;
            _updates?.Dispose();
            _updates = null;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private sealed class Page
        {
            public Page(IntPtr pageHandle, HwndSource source, HardwarePickerControl control, KeyboardFilter keyboard)
            {
                Keyboard = keyboard;
                PageHandle = pageHandle;
                Source = source;
                Control = control;
            }

            public IntPtr PageHandle { get; }

            public HwndSource Source { get; }

            public HardwarePickerControl Control { get; }

            public KeyboardFilter Keyboard { get; }
        }

        /// <summary>Adapta el teclado de una página alojada en el panel de Solid Edge.</summary>
        private sealed class KeyboardFilter
        {
            private const int WmKeyFirst = 0x0100;
            private const int WmKeyLast = 0x0109;

            /// <summary>Separación máxima entre las dos copias de un mismo mensaje.</summary>
            private static readonly long DuplicateWindowTicks = System.Diagnostics.Stopwatch.Frequency / 200;

            private int _lastMessage;
            private IntPtr _lastWParam;
            private IntPtr _lastLParam;
            private long _lastTimestamp;
            private bool _expectingDuplicate;

            public KeyboardFilter()
            {
                Hook = Filter;
            }

            /// <summary>Delegado único, para poder retirarlo de la ventana.</summary>
            public HwndSourceHook Hook { get; }

            private IntPtr Filter(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                // Sin esto el host trata el panel como un diálogo y se queda con Tab, flechas e Intro.
                if (msg == WmGetDlgCode)
                {
                    handled = true;
                    return new IntPtr(DlgcWantAllKeys | DlgcWantChars | DlgcWantArrows | DlgcWantTab);
                }
                if (msg < WmKeyFirst || msg > WmKeyLast) return IntPtr.Zero;

                // Solid Edge 2026 entrega dos veces seguidas cada mensaje de teclado a la página: sin
                // descartar la copia, cada tecla escribe dos caracteres y Tab salta dos controles. La
                // repetición por tecla mantenida llega mucho más espaciada y no se confunde con ella.
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_expectingDuplicate
                    && msg == _lastMessage
                    && wParam == _lastWParam
                    && lParam == _lastLParam
                    && now - _lastTimestamp <= DuplicateWindowTicks)
                {
                    _expectingDuplicate = false;
                    handled = true;
                    return IntPtr.Zero;
                }

                _lastMessage = msg;
                _lastWParam = wParam;
                _lastLParam = lParam;
                _lastTimestamp = now;
                _expectingDuplicate = true;
                return IntPtr.Zero;
            }
        }
    }
}
