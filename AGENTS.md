# SE_HardwareInserter: instrucciones del proyecto

`AGENTS.md` es la única fuente de instrucciones para todos los agentes; Claude Code la carga mediante `agents-md`. No crees `CLAUDE.md`: desactivaría esa carga. Consulta solo el código y documentación relacionados con la tarea.

## Arquitectura y compatibilidad

Add-in COM cargado por Solid Edge mediante `ISolidEdgeAddIn.OnConnection`; recibe la instancia de `Application`. No es una macro ni un EXE y no obtiene la aplicación mediante `Marshal.GetActiveObject`. El botón de la ribbon de ensamblaje muestra el panel WPF `HardwarePickerControl`, alojado en una página acoplable de Solid Edge (EdgeBar) por ensamblaje (`EdgeBarPageHost`); la librería y los diámetros leídos se comparten entre paneles (`SharedHardwareLibrary`).

| Proyecto | Responsabilidad |
| --- | --- |
| `SE_HardwareInserter.Core` | Dominio, `FileSystemFastenerLibrary`, `Settings/SettingsStore`, `LocalHardwareCache/LocalHardwareCopy`; sin COM |
| `SE_HardwareInserter.SolidEdge` | Captura, inserción, restricciones y resolución geométrica con interop |
| `SE_HardwareInserter.AddIn` | Ciclo de vida COM, WPF y coordinación de Core con Solid Edge |
| `SE_HardwareInserter.Core.Tests` | xUnit y FluentAssertions; lógica sin COM |

- `Directory.Build.props` fija `net48`, C# 9, nullable y errores de nulabilidad. Conserva esos límites por compatibilidad COM; una skill genérica no autoriza migrarlos.
- Compila el add-in en x64. `Interop.SolidEdge` usa `EmbedInteropTypes=false` y se distribuye con el add-in; cambiarlo exige validar registro, eventos y arranque reales.
- La solución es `SE_HardwareInserter.slnx`. Los cuatro locks de NuGet están versionados: restauración bloqueada en builds normales y CI. Solo en un cambio de dependencias autorizado, restaura sin bloqueo, revisa los cuatro diffs y vuelve a `--locked-mode`.
- Comentarios y XML docs en español; identificadores en inglés. Documenta contratos públicos y decisiones no evidentes. `GenerateDocumentationFile=true` y `NoWarn 1591` no convierten cada detalle interno en documentación obligatoria.

## Biblioteca, inserción y recursos

El catálogo escanea recursivamente archivos `*.par`; no usa índice JSON ni importación Excel. El usuario elige la raíz con «Carpeta...» y se guarda únicamente `RootPath` en `%AppData%\SE_HardwareInserter\settings.json`. Si falta o no existe, se usa `defaultRootPath` de un `defaults.json` opcional junto a las DLL, con variables de entorno expandidas (`LibraryDefaults`). La ruta concreta de una organización va en ese archivo de la instalación, nunca en el código ni en el repositorio. El watcher conserva el árbol vivo, `RelativePath` y `Filename` sin inferir metadatos de nombres.

Antes de insertar, `LocalHardwareCache.EnsureLocalCopy` copia el `.par` a `Hardware/` junto al ensamblaje: una sola carpeta, sin subcarpetas, manifiestos ni bloqueos (petición del usuario). Reutiliza un archivo con el mismo SHA-256; si el nombre existe con otro contenido no lo sobrescribe (las piezas colocadas apuntan a él) y usa `nombre (2).par`, `(3)`… La copia va a un `.copy-*.tmp` y `File.Move`, que no sobrescribe, resuelve la carrera entre instancias. Pasa `LocalHardwareCopy.LocalPath` a Solid Edge. Los ensamblajes antiguos conservan `Hardware/.se-hardware-inserter/<hash>/`: no se migran ni se borran.

Solo el trabajo de copia, el escaneo de la carpeta de la librería y la lectura de sus diámetros se ejecutan fuera del hilo STA de Solid Edge; el resto de llamadas COM vuelve a él. El flujo es: «Detectar agujeros» arranca `LocateCommand` (alcance Operación o Pieza) → `SolidEdgeHelper.DetectHoles` agrupa las caras cilíndricas cóncavas de la pieza (`HoleGrouper`), busca su apoyo plano por adyacencia y descarta los agujeros que ya tienen un vástago (cilindro convexo) con relación axial a su cara → el panel lista los agujeros por diámetro, los resalta y filtra el árbol con `HoleFit` → «Aceptar» coloca el hardware en cada agujero del grupo (automática → selección guiada con `GuidedFacePicker`/`ManualScrewFaces` → conservar libre o cancelar). Ya no se captura el `SelectSet`: la herramienta de selección por defecto entrega occurrences, no caras. Ambigüedad o topología insuficiente no autorizan escoger una cara arbitraria, y una posición cuyo sentido no puede comprobarse no se conserva. Retirar el panel (cerrar el documento o descargar el add-in) revierte la occurrence pendiente.

El diámetro nominal del hardware se lee sin abrir el archivo (`HardwarePropertyReader`, propiedad personalizada `d` o las de `diameterPropertyNames` en `defaults.json`) y solo vive en memoria; los archivos solo en la nube no se leen. Solo se detectan agujeros de piezas colocadas directamente en el ensamblaje activo.

Los logs son best-effort en `%LocalAppData%\SE_HardwareInserter\logs`, rotan a 5 MB y se conservan 14 días. `operationId` relaciona copia, inserción, restricciones, commit y rollback.

## Contratos COM

Verifica nuevas firmas y enums contra el ensamblado referenciado o type library. Comprueba las herramientas e instalación actuales; una nota histórica de `monodis` no prueba ejecución real.

- `ISolidEdgeAddIn`: `OnConnection(Application, SeConnectMode, AddIn)`, `OnConnectToEnvironment`, `OnDisconnection`. Convierte el parámetro AddIn a `ISEAddInEx` para información y botones.
- Suscribe `OnCommand/OnCommandUpdateUI` convirtiendo `AddInEvents` a la interfaz `ISEAddInEvents_Event`; el cast a la clase `AddInEventsClass` lanza `InvalidCastException` en SE 2026 (`__ComObject` sin `IProvideClassInfo`). `ISEAddInEventsEx` no tiene el wrapper de eventos .NET.
- CatID Assembly: `{26618395-09D6-11d1-BA07-080036230602}`, con llaves: sin ellas `SetAddInInfoEx` falla con «Class not registered».
- Cada nombre de comando de `SetAddInInfoEx` es `"nombre interno\ntexto del botón\ntooltip"`; con un solo campo el botón queda sin texto.
- Sin categorías COM de Solid Edge el CLSID no aparece en el Add-In Manager. El conjunto validado en SE 2026 es `Implemented Categories\{26B1D2D1-2B03-11D2-B589-080036E8B802}`, `Environment Categories\{26618395-…}` y `AutoConnect=1`; no se ha probado cuál de ellas es imprescindible (ver `docs/COM-registration.md`).
- `Occurrence.Body` devuelve E_FAIL en SE 2026: el cuerpo se obtiene de `OccurrenceDocument.Models.Item(1).Body`.
- El panel libera la captura en `BeforeDocumentClose` y `Dispose` fuerza `GC.Collect`/`WaitForPendingFinalizers`, para no retener RCW de documentos cerrados. El cierre con error de SE 2026 al salir («The rollback event cannot allow saving…») no lo causa el add-in: se reprodujo con el add-in desconectado, abriendo, cerrando y saliendo de SE por automatización.
- Panel acoplable: `ISEAddInEx.AddInEdgeBarEvents` da los eventos (`ISEAddInEdgeBarEvents_Event`) y la instancia `AddIn` se convierte a `ISolidEdgeBarEx2` para `AddPageEx2`/`RemovePageEx2`/`SetActivePageEx2`; el `hWnd` devuelto es el padre de un `HwndSource` hijo. En SE 2026 `AddPage` no se lanzó nunca (ni al abrir ni al activar ensamblajes): la página se crea al pulsar el botón y, desde entonces, en `AfterActiveDocumentChange`. El aspa del panel solo oculta la página (no llega `RemovePage` y el botón la vuelve a mostrar). `RemovePage` sí llega al cerrar el documento y no puede vetarse: `HardwarePickerControl.Shutdown` revierte la inserción pendiente. La clave de cada página es el `IUnknown` del documento, sin retener su RCW.
- SE 2026 entrega dos veces cada mensaje de teclado (`WM_KEYDOWN`, `WM_CHAR`, `WM_KEYUP`) a la página, con o sin `WANTS_ACCELERATORS`: `EdgeBarPageHost.KeyboardFilter` descarta la copia y responde `WM_GETDLGCODE` para recibir Tab, flechas e Intro. Sin recurso nativo de bitmap (`nBitmapID` 0) la pestaña del panel sale sin icono y con el título truncado.
- «Guardar como»: el nombre lo escribe el usuario y se valida en `HardwareFileName`; la regla de nombres de una organización nunca va al código, tests ni documentación. Un nombre explícito no recibe sufijo: si existe con otro contenido, `LocalHardwareCache` lanza `IOException`.
- Arrastrar (sustituye a «Insertar libre»): al superar el umbral de arrastre en el árbol, el panel copia el hardware con `CopyToAssemblyAsync` (fuera del STA; sin `SetBusy`, que deshabilitaría el árbol y cortaría el arrastre) y, si el botón sigue pulsado, hace `DragDrop.DoDragDrop` con `DataFormats.FileDrop` de la copia de `Hardware/`. En SE 2026 la ventana del ensamblaje acepta el soltado (efecto `Copy, Link`), abre su comando de ensamblar (FlashFit) con la pieza en el punto de soltado, y con Esc queda libre, sin Ground, enlazada a `Hardware/`. El add-in no crea `InsertionSession` ni ve el resultado. Un arrastre cancelado deja la copia en `Hardware/`.
- Reemplazar: `OccurrenceReplacement` toma del `SelectSet` del ensamblaje activo solo `Occurrence` cuyo padre es su colección `Occurrences`, llama a `Occurrence.Replace(ruta, ReplaceAll: false)` y compara las relaciones (sin Ground) antes y después; `Status` se lee por IDispatch porque cada tipo de relación es una interfaz distinta.
- Instalador: además de la ROT, consulta por WMI si hay un `Edge.exe` vivo (Solid Edge tarda en terminar y bloquea las DLL) y ofrece reintentar; la relectura del registro solo deja constancia en el log y decide la activación por CLSID.
- `SetAddInInfoEx` recibe `ref System.Array` para nombres e IDs, no `ref string[]` o `ref int[]`.
- Flags: `seCmdActive_Enabled=0x1`, `seCmdActive_Remove=0x40`.
- `Body.Faces[FeatureTopologyQueryTypeConstants.igQueryAll]` es un indexador; llamarlo como método produce `CS1955`.
- Para inserción consulta `Occurrences.AddByFilename`, `Relations3d.AddAxial/AddPlanar`, `Face.Geometry/Area` y `AssemblyDocument.Path/Occurrences/Relations3d` en la interop efectiva.
- Comando de selección: `Application.CreateCommand(2 /*seNoDeactivate*/)` y su `Mouse`; los filtros (`LocateMode=1`, `AddToLocateFilter(32 /*cara*/ o 37 /*pieza*/)`) se aplican después de `Start()`. `MouseClick` entrega una `Reference` cuyo `Object` es la `Face`, o una `Occurrence`; el botón 2 es el derecho. Los objetos del evento son prestados: duplícalos con `ComInterop.Duplicate` si se conservan.
- `Face.GetNormal` devuelve la normal exterior del sólido; con ella se distinguen agujeros (cilindro cóncavo) de vástagos y se orientan apoyos y asientos. `Occurrence.GetMatrix` es de vector fila: ejes de la pieza en 0-2, 4-6 y 8-10, origen en 12-14 (m).
- `Relations3d.AddPlanar(..., NormalsAligned, ...)`: en SE 2026 el valor `true` dejó la cabeza contra el apoyo y `false` enrasada en todas las pruebas, al revés de lo que sugiere el nombre. No te fíes del parámetro: `InsertionSession` prueba ambos y decide con la comprobación posterior del asiento (`dot <= -0.99`).
- Agujeros ocupados: `AxialRelation3d.GetElement1/2` devuelve la `Reference` de cada lado, emparejada con `Occurrence1/2`; su `Face.ID` es la clave del agujero. Solo ocupa el agujero una relación cuyo otro lado es un cilindro convexo: dos agujeros alineados entre sí siguen libres.
- Validación real sin cerrar el Solid Edge de la persona: compila en otra configuración, regístrala con `Register-SEHardwareInserterAddIn -AssemblyPath`, lanza un segundo `Edge.exe` con el ensamblaje de prueba como argumento y mide el resultado abriendo una copia guardada. Los clientes COM externos siguen enlazando la primera instancia.

La conversión de metros a mm usa 1000; valida unidades contra un documento real antes de aceptar medidas. La clasificación geométrica, ribbon y compatibilidad SE2022-SE2026 necesitan aceptación real. Si no aparece el botón, comprueba HKCU, bitmap e identificador del entorno. La versión NuGet 220.2.0 por sí sola no demuestra compatibilidad de runtime.

## Comandos y validación

```powershell
dotnet restore SE_HardwareInserter.slnx --locked-mode
dotnet build src/SE_HardwareInserter.AddIn/SE_HardwareInserter.AddIn.csproj -c Debug -p:Platform=x64 --no-restore
dotnet test tests/SE_HardwareInserter.Core.Tests/SE_HardwareInserter.Core.Tests.csproj --no-restore
.\dev\check-prerequisites.ps1
```

Usa `--filter "FullyQualifiedName~<nombre>"` para una regresión concreta y `-Profile Packaging` en el diagnóstico de empaquetado. En implementación completa el comportamiento solicitado y corrige fallos propios con comprobaciones pertinentes. En cambios solo de instrucciones revisa diff y referencias; no requiere compilar o registrar COM.

En Linux puede faltar `testhost.net48.exe`. Usa Windows o un runner Mono/xUnit compatible existente; no añadas y reviertas paquetes por rutina para sortear el host. Declara qué prueba no pudo ejecutarse. Tests de lógica o gateways simulados no demuestran integración COM.

Registro local autorizado: `dev/register-addin.ps1` (opcional `-Config Release`); retirada: `dev/unregister-addin.ps1`. Usan el contrato per-user HKCU de 64 bits en `dev/SEHardwareInserter.Registration.psm1`; RegAsm solo regenera el golden. Estos comandos modifican registro y no son checks documentales.

## Publicación

Para release consulta `validation/solid-edge/README.md`. Conserva build/tests Windows x64 y CodeQL en PRs/pushes a main. Dependabot actualiza NuGet y Actions contra main.

Una release firmada exige Azure Artifact Signing, perfil Public Trust y OIDC validados. El tag apunta al commit exclusivo con evidencias `SE2022.json`–`SE2026.json`; su padre es el `sourceCommitSha` validado y ese commit no admite otros cambios. El candidato unsigned de CI queda ligado a `GITHUB_SHA` por `source-commit.txt` y solo sirve para la matriz; release reconstruye locked, firma el binario final y ejecuta su smoke.

No versionar `bin/`, `obj/`, `.vs/`, `*.user` ni secretos de firma.
