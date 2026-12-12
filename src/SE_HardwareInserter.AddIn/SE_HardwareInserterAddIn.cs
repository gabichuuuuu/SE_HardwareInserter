using System;
using System.Globalization;
using System.Runtime.InteropServices;
using SE_HardwareInserter.AddIn.UI;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Localization;
using SE_HardwareInserter.SolidEdge;
using SolidEdgeFramework;

namespace SE_HardwareInserter.AddIn
{
    /// <summary>
    /// Add-in COM nativo de Solid Edge para la inserción de hardware (tornillería y anchors) desde
    /// una librería de archivos <c>.par</c> en disco. Se registra como add-in de Solid Edge y aparece
    /// como un botón en la pestaña Add Ins del entorno de ensamblaje. Cada ensamblaje abierto tiene un panel
    /// acoplable (<see cref="HardwarePickerControl"/>, alojado por <see cref="EdgeBarPageHost"/>) y el
    /// botón lo trae al frente.
    /// </summary>
    /// <remarks>
    /// Implementa <see cref="ISolidEdgeAddIn"/>, el contrato COM que Solid Edge invoca al cargar/descargar
    /// el add-in. Las firmas se verificaron desensamblando <c>Interop.SolidEdge.dll 220.2.0</c> con
    /// <c>monodis</c>. El add-in se compila contra 220.2.0 (SE 2022) con
    /// <c>EmbedInteropTypes=false</c>. La compatibilidad de ejecución debe validarse en la matriz
    /// de Solid Edge 2022-2026 antes de publicar una versión de producción.
    /// </remarks>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    [Guid("DC87125A-6DBF-43A5-968B-2578CCBFC158")]
    [ProgId("SE_HardwareInserter.AddIn")]
    public sealed class SE_HardwareInserterAddIn : ISolidEdgeAddIn, IDisposable
    {
        /// <summary>GUID del entorno de ensamblaje de Solid Edge (SolidEdgeSDK.EnvironmentCategories.Assembly).</summary>
        private const string AssemblyEnvCatId = "{26618395-09D6-11d1-BA07-080036230602}";

        /// <summary>Categoría del comando: Solid Edge la muestra como grupo de la pestaña Add Ins (Complementos).</summary>
        private const string RibbonCategory = "Hardware";

        /// <summary>
        /// Versión de la interfaz del add-in que Solid Edge compara con la guardada. Hay una por
        /// idioma porque Solid Edge guarda el botón con su texto: al cambiar de idioma debe rehacerlo.
        /// </summary>
        private const int GuiVersionEnglish = 3;
        private const int GuiVersionSpanish = 4;
        private const int GuiVersionDutch = 5;
        private const int GuiVersionMalay = 6;

        /// <summary>ID numérico del comando "Insertar Hardware" (cualquier valor &gt; 32768 sirve; los &lt; 32768 son de SE).</summary>
        private const int CmdInsertarHardware = 33000;

        private Application? _application;
        private ISEAddInEvents_Event? _addInEvents;
        private EdgeBarPageHost? _edgeBarPages;
        private SolidEdgeHelper? _solidEdgeHelper;
        private IAppLogger _logger = NullAppLogger.Instance;
        private readonly string _lifecycleOperationId = Guid.NewGuid().ToString("N");
        private bool _disposed;

        /// <summary>
        /// Llamado por Solid Edge al cargar el add-in. Cachea la instancia de <see cref="Application"/>,
        /// suscribe los eventos de comando y registra el botón en la ribbon del entorno de ensamblaje.
        /// </summary>
        public void OnConnection(object Application, SeConnectMode ConnectMode, SolidEdgeFramework.AddIn AddInInstance)
        {
            var step = "logger";
            try
            {
                _logger = new FileAppLogger();
                _application = (Application)Application;
                _logger.Info(_lifecycleOperationId, "connection", "Comienza la conexión del add-in.");

                // Antes de crear ningún texto: el idioma elegido en el instalador o, sin él, el de Windows.
                step = "language";
                var installerLanguage = InstallerLanguage.Read();
                L10n.Language = InstallerLanguage.Resolve(installerLanguage, CultureInfo.CurrentUICulture);
                _logger.Info(
                    _lifecycleOperationId,
                    "connection",
                    "Idioma de la interfaz: " + L10n.Language + ".",
                    context: new System.Collections.Generic.Dictionary<string, string>
                    {
                        ["installerLanguage"] = installerLanguage ?? "unavailable",
                        ["windowsUiCulture"] = CultureInfo.CurrentUICulture.Name,
                    });

                _solidEdgeHelper = new SolidEdgeHelper(new IndexBasedScrewGeometryResolver(), _logger);

                // Solid Edge devuelve un __ComObject sin IProvideClassInfo: no admite cast a la
                // clase AddInEventsClass, solo a la interfaz de eventos (QueryInterface sobre
                // IConnectionPointContainer). Validado en SE 2026.
                step = "events";
                var addInEx = (ISEAddInEx)AddInInstance;
                _addInEvents = (ISEAddInEvents_Event)addInEx.AddInEvents;
                _addInEvents.OnCommand += OnCommand;
                _addInEvents.OnCommandUpdateUI += OnCommandUpdateUI;

                // Solid Edge guarda en HKCU la interfaz de cada add-in (Toolbars, GuiVersion) y
                // la descarta cuando GuiVersion cambia: súbela si cambian los comandos, su sitio o
                // sus iconos. La 1 retiró la pestaña «Hardware» de AddCommandBarButton, la 2
                // trae el icono del botón y de la 3 a la 6 su texto en inglés, español, neerlandés
                // y malayo.
                step = "GuiVersion";
                addInEx.GuiVersion = L10n.Language switch
                {
                    UiLanguage.Spanish => GuiVersionSpanish,
                    UiLanguage.Dutch => GuiVersionDutch,
                    UiLanguage.Malay => GuiVersionMalay,
                    _ => GuiVersionEnglish,
                };

                // Registrar el comando en la ribbon del entorno de ensamblaje.
                step = "SetAddInInfoEx2";
                // Formato de Solid Edge: "nombre interno\ntexto del botón\ntooltip".
                Array commandNames = new string[]
                {
                    "SEHardwareInserter_Insert\n" + InsertButtonText + "\n" + L10n.T(
                        "Inserts fasteners from the local library",
                        "Inserta tornillería desde la librería local",
                        "Voegt bevestigingsmiddelen in uit de lokale bibliotheek",
                        "Memasukkan pengikat daripada pustaka setempat"),
                };
                Array commandIds = new int[] { CmdInsertarHardware };
                // Con icono, el estilo automático lo pinta pequeño y sin texto: icono grande y
                // texto debajo, validado en SE 2026. Los monocromos -1 no se usan.
                Array buttonStyles = new int[] { (int)SeButtonStyle.seButtonIconAndCaptionBelow };
                ((ISEAddInEx2)AddInInstance).SetAddInInfoEx2(
                    ResourceFilename: GetType().Assembly.Location,
                    EnvironmentCatID: AssemblyEnvCatId,
                    CategoryName: RibbonCategory,
                    IDColorBitmapMedium: NativeResourceIds.InsertButtonMedium,
                    IDColorBitmapLarge: NativeResourceIds.InsertButtonLarge,
                    IDMonochromeBitmapMedium: -1,
                    IDMonochromeBitmapLarge: -1,
                    NumberOfCommands: 1,
                    CommandNames: ref commandNames,
                    CommandIDs: ref commandIds,
                    CommandButtonStyles: ref buttonStyles);

                // Sin AddCommandBarButton: crearía una pestaña propia con el mismo botón que Solid
                // Edge ya pone en Add Ins, y el usuario lo vería en dos sitios.
                step = "EdgeBar";
                _edgeBarPages = new EdgeBarPageHost(
                    _application,
                    AddInInstance,
                    _solidEdgeHelper,
                    _logger,
                    _lifecycleOperationId,
                    AssemblyEnvCatId);
                _logger.Info(_lifecycleOperationId, "connection", "Add-in conectado y comando registrado.");
            }
            catch (Exception ex)
            {
                _logger.Error(
                    _lifecycleOperationId,
                    "connection",
                    "Falló la conexión del add-in.",
                    ex,
                    new System.Collections.Generic.Dictionary<string, string> { ["step"] = step });
                CleanupOwnedState("connection-cleanup");
                _logger.Info(_lifecycleOperationId, "connection-cleanup", "Cleanup de conexión finalizado.");
                _logger = NullAppLogger.Instance;
            }
        }

        /// <summary>Llamado por Solid Edge al conectar el add-in a un entorno concreto.</summary>
        public void OnConnectToEnvironment(string EnvCatID, object pEnvironmentDispatch, bool bFirstTime)
        {
            // No-op: solo actuamos en el entorno de ensamblaje, que ya se registra en OnConnection.
        }

        /// <summary>Llamado por Solid Edge al descargar el add-in. Libera todos los recursos COM.</summary>
        public void OnDisconnection(SeDisconnectMode DisconnectMode)
        {
            Dispose();
        }

        private void OnCommand(int CommandID)
        {
            if (CommandID != CmdInsertarHardware) return;
            ShowPanel();
        }

        private void OnCommandUpdateUI(
            int CommandID,
            ref int CommandFlags,
            out string MenuItemText,
            ref int BitmapID)
        {
            MenuItemText = string.Empty;
            if (CommandID != CmdInsertarHardware) return;

            // Habilitar el botón solo si hay un ensamblaje activo.
            var enabled = IsAssemblyActive();
            const int SeCmdActive_Enabled = 0x00000001;
            const int SeCmdActive_Remove = 0x00000040;
            CommandFlags = enabled ? SeCmdActive_Enabled : SeCmdActive_Remove;
            MenuItemText = InsertButtonText;
        }

        /// <summary>Texto del botón de la ribbon.</summary>
        private static string InsertButtonText => L10n.T("Insert Hardware", "Insertar Hardware", "Hardware invoegen", "Masukkan Perkakasan");

        private bool IsAssemblyActive()
        {
            if (_application == null) return false;
            try
            {
                return _application.ActiveDocumentType ==
                    SolidEdgeFramework.DocumentTypeConstants.igAssemblyDocument;
            }
            catch (COMException)
            {
                return false;
            }
        }

        private void ShowPanel()
        {
            try
            {
                _edgeBarPages?.ShowForActiveDocument();
            }
            catch (Exception ex)
            {
                // El callback COM no debe romper el host.
                _logger.Error(_lifecycleOperationId, "panel", "No se pudo mostrar el panel de hardware.", ex);
            }
        }

        /// <summary>
        /// Función de registro invocada por <c>regasm /codebase</c>. Escribe la subclave
        /// <c>HKCU\Software\Solid Edge\Add-Ins\{CLSID}</c> con la descripción y visibilidad del add-in.
        /// </summary>
        [ComRegisterFunction]
        public static void RegisterAddIn(Type t)
        {
            var clsid = t.GUID.ToString("B");
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                $@"Software\Solid Edge\Add-Ins\{clsid}");
            // En inglés en todas las instalaciones: el valor forma parte del contrato de registro.
            key.SetValue("Description", "SE_HardwareInserter: inserts fasteners and anchors from a local library.");
            key.SetValue("Summary", "Add-in for automatic hardware insertion in Solid Edge assemblies.");
            key.SetValue("Visible", 1, Microsoft.Win32.RegistryValueKind.DWord);
        }

        /// <summary>Función de desregistro invocada por <c>regasm /u</c>. Borra la subclave del add-in.</summary>
        [ComUnregisterFunction]
        public static void UnregisterAddIn(Type t)
        {
            var clsid = t.GUID.ToString("B");
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(
                $@"Software\Solid Edge\Add-Ins\{clsid}", throwOnMissingSubKey: false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _logger.Info(_lifecycleOperationId, "disconnection", "Comienza la desconexión del add-in.");
                CleanupOwnedState("disconnection");
            }
            finally
            {
                _solidEdgeHelper = null;
                _application = null;

                // Los RCW que queden sin liberar explícitamente se liberarían en el finalizador
                // del CLR cuando Solid Edge ya está desmontando sus objetos. Se fuerza aquí, con
                // Solid Edge aún operativo.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                GC.WaitForPendingFinalizers();

                _logger.Info(_lifecycleOperationId, "disconnection", "Add-in desconectado.");
                _logger = NullAppLogger.Instance;
            }
        }

        private void CleanupOwnedState(string phase)
        {
            var pages = _edgeBarPages;
            _edgeBarPages = null;
            try
            {
                pages?.Dispose();
            }
            catch (Exception ex)
            {
                _logger.Error(_lifecycleOperationId, phase, "No se pudieron retirar los paneles del add-in.", ex);
            }

            var addInEvents = _addInEvents;
            _addInEvents = null;
            if (addInEvents != null)
            {
                try
                {
                    addInEvents.OnCommand -= OnCommand;
                    addInEvents.OnCommandUpdateUI -= OnCommandUpdateUI;
                }
                catch (Exception ex)
                {
                    _logger.Error(_lifecycleOperationId, phase, "No se pudieron desuscribir los eventos del add-in.", ex);
                }
                finally
                {
                    try
                    {
                        if (Marshal.IsComObject(addInEvents)) Marshal.ReleaseComObject(addInEvents);
                    }
                    catch (Exception ex)
                    {
                        _logger.Error(_lifecycleOperationId, phase, "No se pudo liberar AddInEvents.", ex);
                    }
                }
            }

            _solidEdgeHelper = null;
            // Application pertenece a Solid Edge y nunca se libera con ReleaseComObject.
            _application = null;
        }
    }
}
