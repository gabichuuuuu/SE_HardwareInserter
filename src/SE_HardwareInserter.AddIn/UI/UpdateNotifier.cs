using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using SE_HardwareInserter.Core.Diagnostics;
using SE_HardwareInserter.Core.Localization;
using SE_HardwareInserter.Core.Preferences;
using SE_HardwareInserter.Core.Updates;

namespace SE_HardwareInserter.AddIn.UI
{
    /// <summary>Fase del aviso de actualización que muestran los paneles.</summary>
    internal enum UpdateState
    {
        /// <summary>No hay versión nueva, aún no se sabe o la búsqueda está desactivada.</summary>
        None,

        /// <summary>Hay una versión nueva que se puede instalar.</summary>
        Available,

        /// <summary>Se está descargando y verificando el instalador.</summary>
        Downloading,

        /// <summary>El instalador espera a que se cierre Solid Edge para instalar.</summary>
        Scheduled,

        /// <summary>La descarga o el arranque del instalador fallaron; se puede reintentar.</summary>
        Failed,
    }

    /// <summary>
    /// Busca una versión nueva una vez por sesión de Solid Edge, compartida por todos los paneles.
    /// La búsqueda y la descarga van fuera del hilo de Solid Edge y sus fallos solo se registran: sin
    /// red no se muestra nada. «Actualizar» descarga el instalador, comprueba su SHA-256 y lo arranca
    /// con <c>/WAITFORSOLIDEDGE</c>: las DLL del add-in están cargadas, así que el instalador espera a
    /// que Solid Edge se cierre y entonces instala en silencio.
    /// </summary>
    internal sealed class UpdateNotifier : IDisposable
    {
        internal const string InstallerArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /WAITFORSOLIDEDGE";
        private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

        private readonly Dispatcher _dispatcher;
        private readonly IAppLogger _logger;
        private readonly UpdateClient _client = new UpdateClient();
        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();
        private readonly string _operationId = Guid.NewGuid().ToString("N");
        private volatile bool _disposed;

        /// <summary>Debe construirse en el hilo de la interfaz de Solid Edge.</summary>
        public UpdateNotifier(IAppLogger logger)
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            if (!LibraryDefaults.ReadCheckForUpdates(LibraryDefaults.GetDefaultsFilePath()))
            {
                Log("Búsqueda de actualizaciones desactivada en defaults.json.");
                return;
            }
            _ = CheckAsync();
        }

        /// <summary>Cambió el estado; se entrega en el hilo de Solid Edge.</summary>
        public event EventHandler? Changed;

        public UpdateState State { get; private set; }

        /// <summary>La versión nueva, si se encontró.</summary>
        public UpdateManifest? Manifest { get; private set; }

        /// <summary>Motivo del último fallo, ya redactado para mostrarlo.</summary>
        public string FailureMessage { get; private set; } = string.Empty;

        /// <summary>Descarga, verifica y arranca el instalador. Se llama desde el hilo de Solid Edge.</summary>
        public async void StartUpdate()
        {
            var manifest = Manifest;
            if (manifest == null || _disposed || (State != UpdateState.Available && State != UpdateState.Failed)) return;

            SetState(UpdateState.Downloading, string.Empty);
            try
            {
                var directory = Path.Combine(Path.GetTempPath(), "SE_HardwareInserter", "update");
                var installer = await Task.Run(
                    () => _client.DownloadInstallerAsync(manifest, directory, _cancellation.Token),
                    _cancellation.Token).ConfigureAwait(false);
                if (_disposed) return;

                // /LANG: la actualización conserva el idioma que ve el usuario aunque no haya dato del instalador.
                var arguments = InstallerArguments + " /LANG=" + InstallerLanguage.NameOf(L10n.Language);
                using (Process.Start(new ProcessStartInfo(installer, arguments) { UseShellExecute = false }))
                {
                    // Solo se arranca: el instalador sigue vivo tras cerrar Solid Edge.
                }
                Log("Instalador de la versión " + manifest.VersionText + " arrancado; espera a que se cierre Solid Edge.");
                SetState(UpdateState.Scheduled, string.Empty);
            }
            catch (Exception) when (_disposed)
            {
                // El add-in se descarga: no hay nada que mostrar.
            }
            catch (Exception exception)
            {
                // async void en un add-in: ninguna excepción puede escapar hacia Solid Edge.
                LogError("No se pudo preparar la actualización.", exception);
                var reason = exception is Win32Exception
                    ? L10n.T(
                        "Windows did not allow the installer to start.",
                        "Windows no dejó arrancar el instalador.",
                        "Windows heeft het installatieprogramma niet laten starten.",
                        "Windows tidak membenarkan pemasang dimulakan.")
                    : exception is InvalidDataException
                        ? exception.Message
                        : L10n.T("The installer could not be downloaded.", "No se pudo descargar el instalador.", "Het installatieprogramma kon niet worden gedownload.", "Pemasang tidak dapat dimuat turun.");
                SetState(UpdateState.Failed, reason);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cancellation.Cancel();
            _cancellation.Dispose();
        }

        private async Task CheckAsync()
        {
            try
            {
                var current = UpdateClient.CurrentVersion();
                UpdateManifest? manifest;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token))
                {
                    timeout.CancelAfter(CheckTimeout);
                    manifest = await Task.Run(() => _client.FindNewerAsync(current, timeout.Token), timeout.Token)
                        .ConfigureAwait(false);
                }

                if (manifest == null)
                {
                    Log("No hay una versión más nueva que " + current.ToString() + ".");
                    return;
                }
                Log("Versión nueva disponible: " + manifest.VersionText + ".");
                await _dispatcher.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    Manifest = manifest;
                    State = UpdateState.Available;
                    Changed?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (Exception exception) when (!_disposed)
            {
                // Sin red, con proxy o sin manifiesto publicado: solo queda en el log.
                Log("No se pudo comprobar si hay una versión nueva: " + exception.GetType().Name + ".");
            }
            catch (Exception)
            {
                // El add-in se descarga durante la búsqueda.
            }
        }

        private void SetState(UpdateState state, string failureMessage)
        {
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.BeginInvoke(new Action(() => SetState(state, failureMessage)));
                return;
            }
            if (_disposed) return;
            State = state;
            FailureMessage = failureMessage;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void Log(string message)
        {
            try
            {
                _logger.Info(_operationId, "update", message);
            }
            catch (Exception)
            {
                // El diagnóstico no puede alterar el panel.
            }
        }

        private void LogError(string message, Exception exception)
        {
            try
            {
                _logger.Error(
                    _operationId,
                    "update",
                    message,
                    exception,
                    new Dictionary<string, string> { ["version"] = Manifest?.VersionText ?? "unavailable" });
            }
            catch (Exception)
            {
                // El diagnóstico no puede alterar el panel.
            }
        }
    }
}
