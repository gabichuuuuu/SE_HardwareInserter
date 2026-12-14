# SE_HardwareInserter

[![CI](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/ci.yml/badge.svg)](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/ci.yml)
[![CodeQL](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/codeql.yml/badge.svg)](https://github.com/gabichuuuuu/SE_HardwareInserter/actions/workflows/codeql.yml)
[![Licencia: MIT](https://img.shields.io/badge/licencia-MIT-blue.svg)](LICENSE)

**Tornillos, pernos y pasadores en un ensamblaje de Solid Edge en pocos clics.**
Selecciona una pieza o una operación de agujero: el add-in encuentra sus agujeros, muestra solo el
hardware que encaja y coloca uno en cada agujero con las relaciones adecuadas.

[English](README.md)

## Qué hace

- **Detecta agujeros**: clic en la pared de un agujero (todos los de esa operación) o en una pieza
  entera. Se agrupan por diámetro y se resaltan; los que ya tienen hardware se omiten.
- **Solo lo que encaja**: filtra tu librería de `.par` por el diámetro nominal de cada archivo.
- **Coloca y restringe**: relación axial y plana, comprobando que la cabeza apoya en su asiento.
  Si no distingue las caras, te pide dos clics.
- **Arrastrar y soltar**: arrastra cualquier elemento al ensamblaje y Solid Edge lo coloca con su
  propio comando.
- **Reemplazar**: cambia piezas colocadas por otro hardware conservando sus relaciones en lo
  posible.
- **Renombrar**: cambia el nombre del archivo del hardware ya colocado sin romper enlaces ni
  relaciones.
- **Archivos ordenados**: cada pieza usada se copia una sola vez a una carpeta `Hardware` junto al
  ensamblaje. Nunca sobrescribe un archivo existente.
- **Actualizaciones**: si hay una versión nueva, el panel lo avisa y la instala con un clic al cerrar
  Solid Edge.

## Requisitos

- Windows con Solid Edge 2022–2026 (64 bits)
- .NET Framework 4.8 (incluido en Windows 10/11 actualizados)

## Instalación

1. Descarga `SE_HardwareInserterSetup-<versión>.exe` desde la [última release](../../releases/latest).
   Las releases no están firmadas y solo se han probado en Solid Edge 2026: si Windows SmartScreen
   avisa, pulsa **Más información** > **Ejecutar de todas formas**.
2. Cierra Solid Edge y ejecuta el instalador. No necesita permisos de administrador: se instala
   solo para tu usuario. El idioma que elijas en el instalador (inglés, español, neerlandés o malayo) es el
   del panel.
3. Abre un ensamblaje **guardado en disco**. El botón **Insertar Hardware** (un tornillo con un **+**
   naranja) está en la pestaña **Add Ins** (Complementos) de la ribbon de ensamblaje, grupo
   **Hardware**.

### Actualizaciones

Al abrir el primer panel de cada sesión de Solid Edge, el add-in consulta en GitHub el `latest.json`
de la [última release](../../releases/latest). Si hay una versión más nueva, el panel muestra
**Hay una versión nueva** con **Actualizar** y **Novedades**. **Actualizar** descarga el instalador,
comprueba que su SHA-256 es el publicado y lo deja esperando: se instala solo al cerrar Solid Edge.

La consulta es una petición HTTPS anónima a `github.com`, con un User-Agent genérico y sin datos del
equipo ni del usuario. Sin red, o si falla, no se muestra nada. Para desactivarla, pon
`"checkForUpdates": false` en `defaults.json` (ver [Preparar la librería](#preparar-la-librería)).

## Primeros pasos

El panel sale en inglés, español, neerlandés o malayo, según el idioma elegido en el instalador; aquí
se usan los textos en español. Para cambiarlo, vuelve a ejecutar el instalador y elige otro.

1. Pulsa **Insertar Hardware**. El panel se acopla junto al PathFinder y, desde entonces, se abre
   solo en cada ensamblaje, también al volver a abrir Solid Edge. Si lo cierras con la X, vuelve
   con **Insertar Hardware**.
2. Pulsa **Carpeta...** y elige la carpeta raíz de tu librería de `.par` (con subcarpetas). Se
   recuerda.
3. **1. Selecciona en Solid Edge**: pulsa **Seleccionar agujeros o vástagos** y haz clic en el
   modelo. Lo que pulses decide qué se toma:
   - la pared de un agujero: los agujeros de su operación;
   - otra cara de una pieza: todos los agujeros de la pieza;
   - el vástago o la rosca de un tornillo: ese vástago, para ponerle tuercas y arandelas.

   Clic derecho, Intro o Esc para terminar. Los agujeros que siguen por piezas apiladas cuentan como
   uno, y los que ya tienen hardware se omiten.
4. **2. Elige el hardware**: queda elegido el grupo que pulsaste y el árbol muestra solo lo que le
   encaja: tornillos de su medida en un agujero (la de la rosca en uno roscado), tuercas y arandelas
   de su medida en un vástago. La primera vez el panel identifica cada candidato por su geometría,
   lo que tarda un momento. El árbol aparece con las carpetas cerradas y recuerda las que abres; las
   abre todas mientras está filtrado.
5. **3. Coloca**: pulsa **Colocar** (o doble clic). Un tornillo va en cada agujero del grupo; una
   tuerca o arandela va en cada vástago, contra la cara libre por donde sale (o contra la arandela
   ya puesta, así que coloca primero la arandela). **Invertir lado de entrada** elige el otro lado
   cuando los dos son posibles.

También en el panel:

- **Guardar como**: nombre de la copia en `Hardware` (por defecto, el de la librería).
- **Reemplazar seleccionadas**: selecciona piezas colocadas en Solid Edge, elige el hardware nuevo
  y pulsa.
- **Renombrar seleccionada**: selecciona una pieza colocada de `Hardware`, escribe el nombre nuevo
  en **Guardar como** y pulsa. Un archivo en uso no se puede renombrar sin romper el enlace, así que
  el add-in guarda una copia con el nombre nuevo y cambia a ella todas las piezas del ensamblaje que
  usaban el archivo anterior, con su posición y sus relaciones. Después guarda el ensamblaje. El
  archivo anterior se queda en `Hardware` por si lo usa otro ensamblaje.
- **Mostrar toda la librería**: enseña también, atenuado, lo que no encaja o no se pudo identificar.

## Preparar la librería

Cada `.par` debería llevar su diámetro nominal en una propiedad personalizada llamada `d`; sin
ella se usa el diámetro de su vástago o taladro. Si una pieza es un tornillo (tiene vástago) o una
tuerca o arandela (tiene un taladro que la atraviesa y nada más estrecho alrededor) se lee de su
geometría, nunca de nombres de archivo o carpeta. Un tornillo encaja en un agujero de paso si su
diámetro está entre un 80 % (agujeros de paso de la serie basta de ISO 273) y el 100 % del
diámetro del agujero, y en uno
roscado si coincide con la rosca. Una tuerca o arandela encaja en un vástago de su medida.

Para que todos los usuarios arranquen con la misma librería, coloca un `defaults.json` junto a las
DLL instaladas (`%LocalAppData%\SE_HardwareInserter\`):

```json
{
  "defaultRootPath": "%USERPROFILE%\\<ruta de la librería>\\Hardware",
  "diameterPropertyNames": ["d"],
  "checkForUpdates": true
}
```

La carpeta elegida con **Carpeta...** tiene prioridad. `diameterPropertyNames` y `checkForUpdates`
son opcionales; `"checkForUpdates": false` desactiva el aviso de actualizaciones.

## Límites conocidos

- Solo piezas colocadas directamente en el ensamblaje activo, no dentro de subconjuntos.
- El hardware necesita una cara plana de asiento: los tornillos avellanados, arrástralos.
- A un agujero roscado modelado a diámetro de broca se le ofrece el diámetro menor. Usa
  **Mostrar toda la librería**.

## Solución de problemas

| Problema | Qué hacer |
| --- | --- |
| No aparece el botón | Comprueba que existe `HKEY_CURRENT_USER\Software\Solid Edge\Add-Ins\{DC87125A-6DBF-43A5-968B-2578CCBFC158}`; si no, reinstala. |
| «Guarde el ensamblaje…» | Guarda primero el ensamblaje (Ctrl+S). |
| «Windows no dejó crear la carpeta Hardware…» | Crea a mano la carpeta `Hardware` junto al ensamblaje desde el Explorador y repite: el add-in copia dentro. Si tampoco puedes, trabaja con una copia del ensamblaje en una carpeta donde puedas escribir. |
| «Windows no deja escribir en la carpeta Hardware…» | El add-in copia el hardware junto al ensamblaje y no tiene permiso en esa carpeta (p. ej. una librería compartida de solo lectura). Trabaja con una copia del ensamblaje en una carpeta donde puedas escribir. |
| Falta una pieza en el árbol | No encaja, no tiene la propiedad `d` o está solo en la nube. Marca **Mostrar toda la librería**. |
| Cualquier otro | Los logs están en `%LocalAppData%\SE_HardwareInserter\logs`. |

## Desarrollo

Compilación, tests, instalador y release en [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) (en inglés).

## Licencia

[MIT](LICENSE)
