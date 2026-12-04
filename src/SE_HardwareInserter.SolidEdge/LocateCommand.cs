using System;
using System.Collections.Generic;
using SE_HardwareInserter.Core.Diagnostics;
using SolidEdgeFramework;

namespace SE_HardwareInserter.SolidEdge
{
    /// <summary>Qué reconoce el cursor mientras el comando de selección está activo.</summary>
    public enum LocateTarget
    {
        /// <summary>Caras: el clic devuelve una <see cref="Reference"/> a la cara pulsada.</summary>
        Face,

        /// <summary>Piezas: el clic devuelve la occurrence pulsada.</summary>
        Part,
    }

    /// <summary>
    /// Comando de selección con el ratón dentro de Solid Edge. Mientras está activo, el cursor solo
    /// reconoce el tipo de objeto pedido y cada clic izquierdo se notifica con el objeto localizado.
    /// El clic derecho, Intro o Esc lo dan por terminado, igual que al iniciar otro comando.
    /// </summary>
    /// <remarks>
    /// Validado en Solid Edge 2026: el filtro de localización solo se respeta si se aplica después
    /// de <c>Command.Start()</c>, y con <c>seLocateSimple</c>. El objeto localizado es prestado:
    /// quien lo reciba debe duplicarlo si lo conserva.
    /// </remarks>
    public sealed class LocateCommand : IDisposable
    {
        private const int NoDeactivate = 2;       // seCmdFlag.seNoDeactivate
        private const int LocateSimple = 1;       // seLocateModes.seLocateSimple
        private const int LocateFaceFilter = 32;  // seLocateFilterConstants.seLocateFace
        private const int LocatePartFilter = 37;  // seLocateFilterConstants.seLocatePart
        private const short LeftButton = 1;
        private const short RightButton = 2;
        private const short EnterKey = 13;
        private const short EscapeKey = 27;

        private readonly IAppLogger _logger;
        private readonly string _operationId = Guid.NewGuid().ToString("N");
        private Command? _command;
        private Mouse? _mouse;
        private DISEMouseEvents_MouseClickEventHandler? _clickHandler;
        private DISECommandEvents_TerminateEventHandler? _terminateHandler;
        private DISECommandEvents_KeyDownEventHandler? _keyDownHandler;
        private bool _finished;
        private bool _terminated;

        private LocateCommand(IAppLogger logger)
        {
            _logger = logger;
        }

        /// <summary>Se lanza con cada objeto localizado por un clic izquierdo.</summary>
        public event Action<object>? Located;

        /// <summary>Se lanza una sola vez cuando el comando termina, lo pida quien lo pida.</summary>
        public event Action? Finished;

        /// <summary>True mientras el comando sigue activo en Solid Edge.</summary>
        public bool IsActive => _command != null && !_finished;

        /// <summary>Crea e inicia el comando en la aplicación indicada.</summary>
        public static LocateCommand Start(Application application, LocateTarget target, IAppLogger logger)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (logger == null) throw new ArgumentNullException(nameof(logger));

            var locate = new LocateCommand(logger);
            try
            {
                locate._command = application.CreateCommand(NoDeactivate);
                locate._mouse = locate._command.Mouse;

                locate._clickHandler = locate.OnMouseClick;
                locate._terminateHandler = locate.OnTerminate;
                locate._keyDownHandler = locate.OnKeyDown;
                locate._mouse.MouseClick += locate._clickHandler;
                locate._command.Terminate += locate._terminateHandler;
                locate._command.KeyDown += locate._keyDownHandler;

                locate._command.Start();

                // El filtro aplicado antes de Start se ignora.
                locate._mouse.ScaleMode = 1;
                locate._mouse.WindowTypes = 1;
                locate._mouse.ClearLocateFilter();
                locate._mouse.LocateMode = LocateSimple;
                locate._mouse.AddToLocateFilter(target == LocateTarget.Face ? LocateFaceFilter : LocatePartFilter);
                locate.Log("Comando de selección iniciado.", target.ToString());
                return locate;
            }
            catch
            {
                locate.Dispose();
                throw;
            }
        }

        /// <summary>Termina el comando si sigue activo. Puede llamarse varias veces.</summary>
        public void Dispose()
        {
            var command = _command;
            var mouse = _mouse;
            _command = null;
            _mouse = null;
            _finished = true;

            try
            {
                if (mouse != null && _clickHandler != null) mouse.MouseClick -= _clickHandler;
                if (command != null && _terminateHandler != null) command.Terminate -= _terminateHandler;
                if (command != null && _keyDownHandler != null) command.KeyDown -= _keyDownHandler;
            }
            catch (Exception)
            {
                // Solid Edge puede haber liberado ya los puntos de conexión del comando terminado.
            }

            if (command != null && !_terminated)
            {
                try
                {
                    command.Done = true;
                }
                catch (Exception ex)
                {
                    LogError("No se pudo terminar el comando de selección.", ex);
                }
            }

            ComInterop.ReleaseOwned(ref mouse);
            ComInterop.ReleaseOwned(ref command);
        }

        private void OnMouseClick(
            short sButton,
            short sShift,
            double dX,
            double dY,
            double dZ,
            object pWindowDispatch,
            int lKeyPointType,
            object pGraphicDispatch)
        {
            if (_finished) return;
            try
            {
                if (sButton == RightButton)
                {
                    Finish();
                    return;
                }
                if (sButton != LeftButton || pGraphicDispatch == null) return;
                Located?.Invoke(pGraphicDispatch);
            }
            catch (Exception ex)
            {
                // Una excepción no puede cruzar al llamador COM.
                LogError("Falló el tratamiento de un clic de selección.", ex);
            }
        }

        private void OnKeyDown(ref short KeyCode, short Shift)
        {
            if (_finished) return;
            if (KeyCode == EnterKey || KeyCode == EscapeKey) Finish();
        }

        private void OnTerminate()
        {
            // Solid Edge ya cerró el comando (otro comando, Esc): no hay que pedirle que termine.
            _terminated = true;
            Finish();
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;
            try
            {
                Finished?.Invoke();
            }
            catch (Exception ex)
            {
                LogError("Falló la notificación de fin de selección.", ex);
            }
        }

        private void Log(string message, string target)
        {
            try
            {
                _logger.Info(
                    _operationId,
                    "locate",
                    message,
                    context: new Dictionary<string, string> { ["target"] = target });
            }
            catch (Exception)
            {
                // El diagnóstico no puede alterar el comando.
            }
        }

        private void LogError(string message, Exception exception)
        {
            try
            {
                _logger.Error(_operationId, "locate", message, exception);
            }
            catch (Exception)
            {
                // El diagnóstico no puede alterar el comando.
            }
        }
    }
}
