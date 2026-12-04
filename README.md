# SE_HardwareInserter

Solid Edge add-in that inserts fasteners and anchors (`.par` files) into the active assembly:
it detects the holes of the feature or part you pick, offers the hardware that fits them and
places it with the matching geometric constraints.

*(Español más abajo / Spanish below)*

## Installation (end user)

1. Download `SE_HardwareInserterSetup-<version>.exe` from the [Releases page](../../releases) of this
   repository, or copy it from a USB drive — it's a single file, with no external dependencies
   and no internet connection required during installation.
2. Double-click to run it. No administrator rights required (it installs under your user profile
   and registers only for your user).
   - Official release assets must carry a valid Authenticode signature. Verify the publisher and
     signature before running them; local developer builds are unsigned.
3. The installer will stop if Solid Edge is open. Close it without forcing termination, install,
   then open Solid Edge 2022-2026 with an assembly **saved to disk**.
4. A **"Insert Hardware"** button should appear on the ribbon of the assembly environment, under
   the "Hardware" category. If it doesn't, see Troubleshooting below.

### Requirements

- Windows with Solid Edge 64-bit 2022-2026 installed.
- .NET Framework 4.8 (preinstalled on up-to-date Windows 10/11).

## First use

The panel is in Spanish; the labels below are the ones it shows.

1. Click "Insertar Hardware" to open the panel. It is a dockable Solid Edge pane, next to
   PathFinder. Once opened, every assembly you
   switch to gets its own.
2. Click **"Carpeta..."** and select the root folder containing your `.par` fastener files (they
   can be organized into nested subfolders, reproduced recursively in the tree). This path is remembered for next
   time.
3. Choose what you will pick, **"Operación"** (a feature) or **"Pieza"** (a part), click
   **"Detectar agujeros"** and click in Solid Edge: the wall of a hole takes every hole of that
   feature, a part takes all its holes. Keep clicking to add more; right-click, Enter or Esc ends
   the detection. The holes are listed by diameter and highlighted in the assembly. Holes that
   already hold hardware (a shank axially related to the hole face) are skipped.
4. Select a diameter in the list: the tree shows only the hardware that fits it. The nominal
   diameter is read from the custom property `d` of each `.par`, and a part fits when it is
   between 75 % of the hole diameter and the hole diameter. **"Mostrar toda la librería"** also
   shows, dimmed, what does not fit or has no diameter property.
5. Select the hardware and click **"Aceptar"** (or double-click it, or press Enter): one is placed in every hole
   of the group, with a planar and an axial relation, and the add-in checks that the head ends
   up against the support face. The head goes in from the counterbore side, from the only side
   with a flat support face, or from the side facing the view; **"Invertir lado de entrada"**
   reverses it. If the shank and seat faces cannot be told apart automatically, the first part
   stays in the assembly and the panel asks for two clicks on it (shank cylinder, then seat
   plane), which are reused for the remaining holes; you can also keep it free or cancel.
   Closing the assembly rolls back a pending insertion; hiding the pane does not. Every file is copied to a single `Hardware` folder next
   to the assembly, with no subfolders or extra files, and SHA-256 verified before it is
   inserted. An identical file already there is reused; a different file with the same name is
   never overwritten, and the new copy gets a suffix (`M8x30 (2).par`).
6. **"Guardar como"** sets the file name of the copy in `Hardware` (it defaults to the library
   name). A name you type never gets a suffix: if it already exists with different content, the
   panel asks for another one.
7. **Drag** an item from the tree onto the assembly window to place it without detecting holes:
   the panel copies it to `Hardware` (with the "Guardar como" name) and Solid Edge places that
   copy with its own assemble command, where you drop it; add relations there or press Esc to
   leave it free. If you cancel the drag, the copy stays in `Hardware`.
8. **"Reemplazar seleccionadas"**: select placed parts in Solid Edge, choose the new hardware in
   the tree and click it. Each part keeps its position and relations as far as Solid Edge can;
   the panel reports relations that were lost or left unsolved.

Known limits: only parts placed directly in the active assembly (not inside subassemblies);
hardware needs a flat seat face, so countersunk screws have to be dragged and placed with Solid Edge and a headless
pin is seated by the end face you pick (it ends up standing on the hole); a tapped hole modelled
at its tap-drill diameter is offered hardware for that smaller diameter (use "Mostrar toda la
librería").

### Default library folder and diameter property

To start every user of a machine or company on the same library, create `defaults.json` next to
the installed DLLs (`%LocalAppData%\SE_HardwareInserter\`):

```json
{
  "defaultRootPath": "%USERPROFILE%\\<library path>\\Hardware",
  "diameterPropertyNames": ["d"]
}
```

Environment variables expand to each user's profile. A folder chosen with "Carpeta..." takes
precedence; if it no longer exists, the `defaults.json` folder is used. `diameterPropertyNames`
is optional and lists the custom properties that may hold the nominal diameter (default `d`).

## Troubleshooting

- **Button doesn't appear on the ribbon**: check that COM registration succeeded — open
  `regedit` and look under `HKEY_CURRENT_USER\Software\Solid Edge\Add-Ins`; the subkey
  `{DC87125A-6DBF-43A5-968B-2578CCBFC158}` should exist. If it doesn't, reinstall or run
  `dev/register-addin.ps1` manually from source.
- **"Save the assembly before inserting hardware"**: the add-in needs the active assembly to
  already have a path on disk (save it first with Ctrl+S).
- **A fastener is missing from the tree**: it only lists what fits the selected hole. Files
  without the diameter property, and cloud files that are not downloaded to the PC, have no known
  diameter; tick "Mostrar toda la librería" to see them.
- **Diagnostics**: daily logs are stored in `%LocalAppData%\SE_HardwareInserter\logs`, rotate at
  5 MB and are retained for 14 days.

## Development

To build from source, run tests, or understand the project's architecture (a COM add-in, not a
standalone app), see [`AGENTS.md`](AGENTS.md).
The per-user COM keys, RegAsm golden and safe migration boundary are documented in
[`docs/COM-registration.md`](docs/COM-registration.md).

To build the installer locally (Windows, with [Inno Setup 6.7.3+](https://jrsoftware.org/isinfo.php)
installed):

```powershell
.\dev\check-prerequisites.ps1 -Profile Packaging
dotnet restore SE_HardwareInserter.slnx --locked-mode
dotnet build src\SE_HardwareInserter.AddIn\SE_HardwareInserter.AddIn.csproj -c Release -p:Platform=x64 --no-restore
ISCC.exe /DMyAppVersion=1.0.0 installer\SE_HardwareInserter.iss
# -> installer\Output\SE_HardwareInserterSetup-1.0.0.exe
.\dev\smoke-install.ps1 -InstallerPath .\installer\Output\SE_HardwareInserterSetup-1.0.0.exe
.\dev\smoke-uninstall.ps1
```

The four `packages.lock.json` files are committed, and normal builds use locked restore. Run an
unlocked restore only when intentionally updating dependencies, then review every lock-file diff.

Pull requests and pushes to `main` must pass the Windows x64 build/test CI and the independent
CodeQL C# analysis. Dependabot proposes weekly NuGet and GitHub Actions updates against `main`.
Signed production publishing remains blocked until Azure Artifact Signing has a validated account,
Public Trust profile and OIDC federation; signing credentials must never be stored in the repository.
It is also blocked until real `SE2022.json` through `SE2026.json` evidence exists. Follow
[`validation/solid-edge/README.md`](validation/solid-edge/README.md): validate one source commit,
then add all five results in a single evidence-only commit and tag that commit.
CI supplies the unsigned acceptance candidate and `source-commit.txt`; the final release rebuilds
locked dependencies, signs a different binary hash and validates it with the installer smoke.

Pushing a `vX.Y.Z` tag triggers the `.github/workflows/release.yml` workflow, which builds,
generates the installer, and publishes it as a GitHub Release asset.

## License

[MIT](LICENSE)

---

# SE_HardwareInserter (Español)

Add-in para Solid Edge que inserta tornillería y anchors (archivos `.par`) en un ensamblaje activo:
detecta los agujeros de la operación o pieza que selecciones, ofrece el hardware que encaja y lo
coloca con las restricciones geométricas correspondientes.

## Instalación (usuario final)

1. Descarga `SE_HardwareInserterSetup-<versión>.exe` desde la
   [página de Releases](../../releases) de este repositorio, o cópialo desde un pendrive — es un
   único archivo, sin dependencias externas ni conexión a internet requerida durante la instalación.
2. Ejecútalo con doble clic. No requiere permisos de administrador (se instala en tu perfil de
   usuario y se registra solo para tu usuario).
   - Los artefactos oficiales deben tener una firma Authenticode válida. Comprueba firma y
     publicador antes de ejecutarlos; las compilaciones locales de desarrollo no están firmadas.
3. El instalador se detiene si Solid Edge está abierto. Ciérralo sin forzar su terminación, instala
   y después abre Solid Edge 2022-2026 con un ensamblaje **guardado en disco**.
4. En la ribbon del entorno de ensamblaje debería aparecer un botón **"Insertar Hardware"** en la
   categoría "Hardware". Si no aparece, revisa la sección de solución de problemas más abajo.

### Requisitos

- Windows con Solid Edge 64-bit 2022-2026 instalado.
- .NET Framework 4.8 (viene preinstalado en Windows 10/11 actualizados).

## Primer uso

1. Pulsa "Insertar Hardware" para abrir el panel. Es un panel acoplable de Solid Edge, junto al
   PathFinder. Una vez abierto, cada ensamblaje al que cambies tiene el suyo.
2. Pulsa **"Carpeta..."** y selecciona la carpeta raíz donde tienes tus archivos `.par` de
   tornillería (las subcarpetas anidadas se reproducen recursivamente en el árbol). Esta
   ruta se recuerda para la próxima vez.
3. Elige qué vas a seleccionar, **"Operación"** o **"Pieza"**, pulsa **"Detectar agujeros"** y haz
   clic en Solid Edge: la pared de un agujero toma todos los agujeros de esa operación; una pieza,
   todos los suyos. Puedes seguir haciendo clic para añadir más; clic derecho, Intro o Esc terminan
   la detección. Los agujeros se listan por diámetro y se resaltan en el ensamblaje. Los que ya
   tienen hardware (un vástago con relación axial a la cara del agujero) se omiten.
4. Selecciona un diámetro de la lista: el árbol muestra solo el hardware que encaja. El diámetro
   nominal se lee de la propiedad personalizada `d` de cada `.par`, y una pieza encaja si está
   entre el 75 % del diámetro del agujero y ese diámetro. **"Mostrar toda la librería"** enseña
   también, atenuado, lo que no encaja o no declara su diámetro.
5. Selecciona el hardware y pulsa **"Aceptar"** (o doble clic, o Intro): se coloca uno en cada agujero del
   grupo, con relación plana y axial, y el add-in comprueba que la cabeza queda contra la cara de
   apoyo. La cabeza entra por el lado del refrentado, por el único lado con cara plana de apoyo o
   por el lado que mira la vista; **"Invertir lado de entrada"** lo cambia. Si no se distinguen
   automáticamente el vástago y el asiento, la primera pieza se queda en el ensamblaje y el panel
   pide dos clics sobre ella (cilindro del vástago y plano de asiento), que se reutilizan en el
   resto de agujeros; también puedes conservarla libre o cancelar. Cerrar el ensamblaje revierte una inserción pendiente; ocultar el panel, no. Cada
   archivo se copia a una única carpeta `Hardware` junto al ensamblaje, sin subcarpetas ni
   archivos auxiliares, y se verifica por SHA-256 antes de insertarse. Si ya hay un archivo
   idéntico se reutiliza; uno distinto con el mismo nombre nunca se sobrescribe y la copia nueva
   lleva sufijo (`M8x30 (2).par`).
6. **"Guardar como"** fija el nombre del archivo copiado a `Hardware` (por defecto, el de la
   librería). Un nombre escrito nunca recibe sufijo: si ya existe con otro contenido, el panel
   pide otro.
7. **Arrastra** un elemento del árbol a la ventana del ensamblaje para colocarlo sin detectar
   agujeros: el panel lo copia a `Hardware` (con el nombre de "Guardar como") y Solid Edge coloca
   esa copia con su propio comando de ensamblar, donde la sueltes; añade allí las relaciones o
   pulsa Esc para dejarla libre. Si cancelas el arrastre, la copia se queda en `Hardware`.
8. **"Reemplazar seleccionadas"**: selecciona piezas ya colocadas en Solid Edge, elige el hardware
   nuevo en el árbol y pulsa el botón. Cada pieza conserva su posición y relaciones en lo que
   Solid Edge pueda; el panel avisa de las relaciones perdidas o sin resolver.

Límites conocidos: solo piezas colocadas directamente en el ensamblaje activo (no dentro de
subconjuntos); el hardware necesita una cara plana de asiento, así que los tornillos avellanados
hay que arrastrarlos y colocarlos con Solid Edge, y un pasador sin cabeza se apoya por la cara del extremo que elijas
(queda de pie sobre el agujero); a un agujero roscado modelado a diámetro de broca se le ofrece
hardware de ese diámetro menor (usa "Mostrar toda la librería").

### Carpeta de librería por defecto y propiedad de diámetro

Para que todos los usuarios de un equipo o de una empresa arranquen con la misma librería, crea
`defaults.json` junto a las DLL instaladas (`%LocalAppData%\SE_HardwareInserter\`):

```json
{
  "defaultRootPath": "%USERPROFILE%\\<ruta de la librería>\\Hardware",
  "diameterPropertyNames": ["d"]
}
```

Las variables de entorno se expanden con el perfil de cada usuario. Si el usuario elige otra
carpeta con «Carpeta...», prevalece la suya; si la suya deja de existir, se vuelve a la de
`defaults.json`. `diameterPropertyNames` es opcional y enumera las propiedades personalizadas que
pueden contener el diámetro nominal (por defecto `d`).

## Solución de problemas

- **No aparece el botón en la ribbon**: comprueba que el registro COM se completó — abre
  `regedit` y busca `HKEY_CURRENT_USER\Software\Solid Edge\Add-Ins`; debería existir la subclave
  `{DC87125A-6DBF-43A5-968B-2578CCBFC158}`. Si no está, reinstala o ejecuta manualmente
  `dev/register-addin.ps1` desde el código fuente.
- **"Guarde el ensamblaje antes de insertar hardware"**: el add-in necesita que el ensamblaje
  activo ya tenga una ruta en disco (guárdalo primero con Ctrl+S).
- **Falta un tornillo en el árbol**: solo se lista lo que encaja en el agujero seleccionado. Los
  archivos sin la propiedad de diámetro, y los de la nube que no están descargados en el PC, no
  tienen diámetro conocido; marca "Mostrar toda la librería" para verlos.
- **Diagnóstico**: los logs diarios se guardan en `%LocalAppData%\SE_HardwareInserter\logs`, rotan
  al alcanzar 5 MB y se conservan durante 14 días.

## Desarrollo

Para compilar desde el código fuente, ejecutar tests o entender la arquitectura del proyecto
(add-in COM, no app standalone), consulta [`AGENTS.md`](AGENTS.md).
El registro COM per-user, el golden de RegAsm y el límite seguro de migración se documentan en
[`docs/COM-registration.md`](docs/COM-registration.md).

Para generar el instalador localmente (Windows, con [Inno Setup 6.7.3+](https://jrsoftware.org/isinfo.php)
instalado):

```powershell
.\dev\check-prerequisites.ps1 -Profile Packaging
dotnet restore SE_HardwareInserter.slnx --locked-mode
dotnet build src\SE_HardwareInserter.AddIn\SE_HardwareInserter.AddIn.csproj -c Release -p:Platform=x64 --no-restore
ISCC.exe /DMyAppVersion=1.0.0 installer\SE_HardwareInserter.iss
# -> installer\Output\SE_HardwareInserterSetup-1.0.0.exe
.\dev\smoke-install.ps1 -InstallerPath .\installer\Output\SE_HardwareInserterSetup-1.0.0.exe
.\dev\smoke-uninstall.ps1
```

Los cuatro `packages.lock.json` están versionados y las compilaciones normales usan restauración
bloqueada. Ejecuta un restore sin bloqueo solo al actualizar dependencias y revisa los cuatro diffs.

Los pull requests y pushes a `main` deben superar el CI de build/tests x64 en Windows y el análisis
C# independiente de CodeQL. Dependabot propone semanalmente actualizaciones de NuGet y GitHub
Actions contra `main`. La publicación firmada de producción permanece bloqueada hasta disponer de
cuenta, perfil Public Trust y federación OIDC válidos en Azure Artifact Signing; las credenciales de
firma nunca se almacenan en el repositorio.
También se bloquea hasta disponer de evidencias reales `SE2022.json` a `SE2026.json`. Sigue
[`validation/solid-edge/README.md`](validation/solid-edge/README.md): valida un source commit,
añade los cinco resultados juntos en un commit exclusivo de evidencias y etiqueta ese commit.
CI proporciona el candidato de aceptación sin firmar y `source-commit.txt`; la release final
reconstruye con locks, firma un hash binario distinto y lo valida con el smoke del instalador.

Un push de un tag `vX.Y.Z` dispara el workflow `.github/workflows/release.yml`, que compila,
genera el instalador y lo publica como asset del Release de GitHub.

## Licencia

[MIT](LICENSE)
