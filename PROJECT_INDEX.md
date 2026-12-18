# Cortador3D Studio — Índice del proyecto

> Snapshot del código: **2026-12-16** · Raíz: `E:\Docs II\Cortador3D` · Versión: **1.0.0**  
> Índice legible por máquina: [`project-index.json`](project-index.json) (54 archivos, 49 tipos C#, 17 pruebas).  
> Guía de usuario y detalles técnicos: [`README.md`](README.md).

## 1. Resumen ejecutivo

| Aspecto | Valor |
| --- | --- |
| Producto | **Cortador3D Studio** — app nativa de escritorio para Windows |
| Stack | C# · .NET 9 · WPF (`net9.0-windows`, x64) |
| Dependencia NuGet | `Clipper2 2.0.0` (offset, booleanos, triangulación; Boost 1.0) |
| Entrada | Imágenes PNG/JPG/BMP/GIF/TIFF; modelos STL/OBJ/GLB |
| CLI | `src/Cortador3D.Cli` → `cortador3d-cli.exe` (`generate`, `inspect`, `ai`, `ai-models`, `options`, `presets`) con salida `--json` para agentes |
| Salida | Cortadores imprimibles en STL binario, 3MF y OBJ (milímetros) |
| Motor de generación | **Geometría 2D por IA** (OpenCode local con visión → SVG); conversión y malla 3D local determinista: `AiSvgShapeExtractor` + `CutterBuilder.Build` |
| CLI | `src/Cortador3D.Cli` → `cortador3d-cli.exe` (`generate`, `inspect`, `ai`, `options`, `presets`) con `--json` |
| Asistente IA | **Opcional y bajo demanda** (`MainWindow.Ai.cs` + `AiService.cs`); solo chat/paramétricos |
| Pruebas | 17/17 correctas (`tests\Cortador3D.Tests`, consola, sin dependencias externas) |
| Generación IA | `AiCutterGeometry` (OpenCode local con visión) → SVG; `AiSvgShapeExtractor` → `ShapeData`; `CutterBuilder` → malla |
| Ejecutable publicado | `dist\Cortador3D\Cortador3D.exe` (~60 MB, self-contained single-file) |
| ZIP distribuible | `dist\Cortador3D-Studio-1.0-win-x64.zip` |
| Acceso directo | `Cortador3D Studio.lnk` → `dist\Cortador3D\Cortador3D.exe` |

**Invariante principal:** la geometría 2D se obtiene de la IA local (`AiCutterGeometry` → OpenCode, salida SVG) y `AiSvgShapeExtractor` la convierte en `ShapeData`; `CutterBuilder` / `MeshBuilder` / `Exporters` son deterministas y no referencian IA ni red. El antiguo pipeline heurístico local (`ImageShapeExtractor` / `ModelShapeExtractor`) ya no se usa en la generación por defecto.

---

## 2. Flujo de datos

```
Archivo (imagen / STL, OBJ, GLB)
        │
        ▼
[MainWindow.LoadSourceAsync]  (background Task, debounce en cambios → BuildNowAsync)
        │
        ├── Imagen ──► ImageShapeExtractor.Extract
        │                 • LoadBitmap → BGRA32 (WPF, máx. 1500 px)
        │                 • BuildSilhouetteMask  (Auto / DarkOnLight / LightOnDark / Alpha / CornerColor)
        │                 • VectorizeMask        (marching squares → Chaikin → RDP → ajuste a mm)
        │                 • detalle del sello    (Auto / DarkLines / EdgesSobel → Zhang-Suen → trazado)
        │
        └── Modelo ──► ModelShapeExtractor.ExtractFromFile
                          • LoadMesh  (STL binario/ASCII, OBJ, GLB glTF 2.0)
                          • RasterizeProjection (eje Z/Y/X, giro, scanline)
                          • VectorizeMask (mismo pipeline que imagen)
        │
        ▼
ShapeData { Loops (mm, CCW, IsHole), DetailLines, WidthMm, HeightMm, Diagnostics }
        │
        ▼
CutterBuilder.Build(shape, CutterConfig)
        • BuildProfile                 (pared + bisel + reborde, perfil cerrado D/Z)
        • PrepareBodyLoop / ValidateRails (simplifica esquinas estrechas; barrido estanco por contorno)
        • placa y relieves del sello   (Clipper2 Inflate/Intersect → extrusión RegionKind.Plate/Detail)
        • asa puente opcional          (MeshBuilder.SweepTube)
        • MeshData.Compact + ValidateMesh (aristas abiertas, no manifold, degenerados, volumen)
        │
        ▼
BuildResult { Mesh, Stats, Validation, Diagnostics }
        │
        ├── CutterViewport.SetMesh   (WPF Viewport3D, materiales por región, cámara orbital; ViewFromBelow)
        ├── ContourPreview.SetData   (vista 2D acotada)
        └── ExportWithDialog         (STL / 3MF / OBJ; sello con relieve → ForUpsideDownPrint)
```

**Disparadores de reconstrucción:** `MainWindow.Config_PropertyChanged` → `ScheduleBuild()` (DispatcherTimer 240 ms) → `BuildNowAsync()`, que **vuelve a extraer la forma desde el archivo** con la configuración actual y luego construye la malla. `_loadVersion` / `_buildVersion` descartan resultados obsoletos.

---

## 3. Índice por módulo

### 3.1 Entrada y UI

| Archivo | Responsabilidad | Tipos / puntos clave |
| --- | --- | --- |
| `src/Cortador3D/App.xaml(.cs)` | Arranque WPF, fusión de `Themes/Theme.xaml`, `StartupUri=MainWindow.xaml`. | `App` |
| `src/Cortador3D/MainWindow.xaml` | Layout completo: barra de título personalizada (`WindowChrome`), panel izquierdo con pestañas **Forma / Perfil / Sello / Asa**, visor central 3D/2D, barra de exportación, panel IA, modal de Ajustes IA, toast, overlays de inicio/carga/avisos. | `SliderField` (×N), `ProfilePreview`, `CutterViewport`, `ContourPreview`, `ViewReliefButton`, `StampUpsideDownCheck`, `DetailModeCombo`, `BackgroundModeCombo`, `ModalOverlay`, `Toast` |
| `src/Cortador3D/MainWindow.xaml.cs` | Estado de la app, carga de fuentes, sincronización de combos, disponibilidad de opciones, plantillas, exportación, guardar/abrir/nuevo proyecto, atajos, drag & drop, argumentos de arranque. | `MainWindow` (partial), `SourceKind` |
| `src/Cortador3D/MainWindow.Ai.cs` | Chat IA perezoso: conexión al primer uso, burbujas, sugerencias, aplicación de parches JSON al `CutterConfig`, modal de Ajustes IA, conexión OpenCode/OpenAI-compatible. | `EnsureAiStartedAsync`, `SendAiAsync`, `ApplyAiPatch`, `ClampConfigToUiRanges`, `UpdateAiStatusUi`, `TestAi_Click`, `SaveAiSettings_Click` |
| `src/Cortador3D/MainWindow.Dev.cs` | Utilidades de automatización: espera de IA y render interno de la ventana a PNG. | `WaitForAiReadyAsync`, `CaptureWindowToPng` |
| `src/Cortador3D/Themes/Theme.xaml` | Paleta oscura + ámbar, iconos vectoriales (geometrías 24×24), estilos de botones, ComboBox, SwitchCheckBox, Slider, ScrollBar, TabControl, tarjetas, tooltips. | `BgBase`, `AccentBrush`, `PrimaryButton`, `SoftButton`, `SwitchCheckBox`, `AppComboBox`, `ConfigTabControl`, `ChoiceRadio`, `ToolToggleButton` |

### 3.2 Controles WPF (`src/Cortador3D/Controls/`)

| Archivo | Responsabilidad | API clave |
| --- | --- | --- |
| `SliderField.xaml(.cs)` | Control reutilizable etiqueta + valor numérico + slider con paso, decimales, unidad y edición de texto (Enter/Escape/flechas). `Value` es DP TwoWay con coerción. | `Value`, `Title`, `Unit`, `Min`, `Max`, `Step`, `Decimals`, `Tooltip` |
| `CutterViewport.xaml(.cs)` | Visor 3D `Viewport3D`: cámara perspectiva Z-up, órbita (botón izq.), paneo (der./central), zoom (rueda), doble clic = `Fit`, luces que siguen a la cámara, rejilla adaptativa oculta bajo el plano, malla plana por región, `ViewFromBelow()` para ver el relieve, `ShowGrid`, `SetMesh(mesh, fitView)`. | `SetMesh`, `Fit`, `ViewFromBelow`, `IsViewedFromBelow`, `ShowGrid`, `HasModel` |
| `ContourPreview.cs` | Blueprint 2D en planta: rejilla punteada, silueta (EvenOdd), halo del reborde, banda de pared, placa del sello, relieves, cotas generales en mm, etiquetas. | `SetData(ShapeData?, CutterConfig?)` |
| `ProfilePreview.cs` | Sección viva de la pared: usa `CutterBuilder.BuildProfile` y dibuja perfil, cota de altura y resumen de pared/bisel/reborde. | `SetConfig(CutterConfig?)` |

### 3.3 Modelos (`src/Cortador3D/Models/`)

`Models/CutterConfig.cs` — enums con `[DisplayName]` y configuración observable (341 líneas):

| Enum | Valores |
| --- | --- |
| `BackgroundMode` | `Auto` (defecto), `DarkOnLight`, `LightOnDark`, `Alpha`, `CornerColor` |
| `EdgeStyle` | `Straight`, `OuterBevel`, `InnerBevel`, `DoubleBevel` |
| `FlangePosition` | `Top`, `Bottom` |
| `DetailMode` | `DarkLines`, `EdgesSobel`, `None`, `Auto` (defecto) |
| `ProjectionAxis` | `Z`, `Y`, `X` |
| `HandleType` | `None`, `Bridge` |

Opciones de `CutterConfig` (todas notifican `PropertyChanged` y se serializan en el proyecto):

- **Forma:** `TargetWidthMm`, `SmoothingLevel`, `PreserveCorners`, `AutoContourDetail`, `SimplifyToleranceMm` (error máximo en modo automático), `ContourMaxVertices` (presupuesto en modo manual), `MinIslandAreaMm2`, `KeepLargestOnly`, `InvertMask`, `FillHoles`.
- **Imagen:** `BackgroundMode`, `AutoThreshold`, `Threshold`, `CleanupRadiusPx`.
- **Modelo:** `ProjectionAxis`, `ModelResolution`, `ModelRotationDeg`.
- **Perfil:** `CutHeightMm`, `WallThicknessMm`, `EdgeStyle`, `EdgeBevelWidthMm`, `EdgeBevelHeightMm`, `FlangeEnabled`, `FlangePosition`, `FlangeWidthMm`, `FlangeThicknessMm`.
- **Sello:** `StampEnabled`, `StampRecessMm`, `StampPlateThicknessMm`, `StampExportUpsideDown` (defecto `true`), `DetailMode`, `DetailThreshold`, `DetailHeightMm`, `DetailWidthMm`, `DetailMarginMm`, `DetailSimplifyMm`.
- **Asa:** `HandleType`, `HandleHeightMm`, `HandleDiameterMm`, `HandleAngleDeg`, `HandleFootLiftMm`.
- **API:** `ApplyPartial(patch)` acepta claves, alias en español/inglés y `JsonElement`; devuelve propiedades aplicadas y dispara `AppliedFromAi`. `ToContextDictionary()` alimenta el contexto del chat. `Clone()` / `CopyFrom()`.

`Models/Geometry.cs` — tipos geométricos y de resultado:

| Tipo | Uso |
| --- | --- |
| `V2`, `V3` | Vectores 2D/3D `double` (mm) con operadores, cross, dot, normalize. |
| `Loop2` | Contorno cerrado: `Points`, `IsHole`, `ParentOuter`, `Area`, `Centroid`, `Min/Max`; `Recalculate()`, `EnsureCcw()`, `ContainsPoint()`, `Clone()`. |
| `PolyWithHoles` | Región rellena: `Outer` (CCW) + `Holes` (CW); `Area()`. |
| `ShapeData` | Salida de extractores: `Loops` (mm), `DetailLines`, `WidthMm`, `HeightMm`, `Diagnostics`; `Primary`. |
| `RegionKind` | `Body`, `Flange`, `Plate`, `Detail`, `Handle` (materiales/leyenda). |
| `MeshData` | `Vertices`, `Triangles`; `SignedVolume`, `EnsureOutward`, `Compact`, `Bounds`, `Append`. |
| `MeshValidation` | `IsValid`, aristas abiertas/no manifold, degenerados, `VolumeCm3`, `Errors`. |
| `BuildStats` | Dimensiones, triángulos, volumen, peso aprox. PLA, contadores, estanqueidad. |
| `BuildResult` | `Mesh`, `Shape`, `Diagnostics`, `Stats`, `Validation`. |

### 3.4 Servicios de generación (`src/Cortador3D/Services/`)

| Archivo | Responsabilidad | Funciones / clases clave |
| --- | --- | --- |
| `ImageShapeExtractor.cs` (470 líneas) | Pipeline de imagen completo. `LoadBitmap` (decode WPF + escala máx. 1500 px). `BuildSilhouetteMask`: elige modo efectivo; `DetectAutomaticMode` → transparencia ≥2% = Alpha; borde uniforme (σ≤26) = Otsu luminancia si blanco/negro, distancia de color si es de color; borde complejo = Otsu con polaridad por brillo. `VectorizeMask`: `FillHoles` opcional, `ContourTracer.TraceSoft` (marching squares interpolado sobre campo suavizado), clasificación exterior/hueco por paridad, `ContourOps.SmoothSimplifyClosed` (suavizado con preservación de esquinas, simplificación adaptativa por error y presupuesto manual de vértices), ajuste exacto al ancho, líneas de detalle. `ChooseAutoDetailMode`: cobertura de píxeles oscuros en interior erosionado dentro de `[0.12%, 42%]` → `DarkLines`; si no → `EdgesSobel` (umbral auto-relajado). Detalle: margen = `WallThickness/2 + DetailMargin`, erosión, componentes pequeños, Zhang-Suen, trazado, Chaikin, RDP, longitud mín. 1,2 mm. | `LoadBitmap`, `Extract`, `BuildSilhouetteMask`, `DetectAutomaticMode`, `VectorizeMask`, `ChooseAutoDetailMode`; `BitmapData` |
| `MaskOps.cs` (396 líneas) | Procesamiento binario: Otsu (histogramas 256), dilatación/erosión separables, apertura/cierre, relleno de huecos por flood-fill, componentes, eliminación de pequeños, Sobel, esqueleto Zhang-Suen, trazado de esqueleto 8-conexo a polilíneas (nodos, uniones, ciclos). | `OtsuThreshold`, `OtsuFromHistogram`, `Dilate`, `Erode`, `OpenClose`, `FillHoles`, `RemoveSmallComponents`, `SobelMagnitude`, `Skeletonize`, `TraceSkeleton` |
| `ContourTracer.cs` | Marching squares sobre rejilla con padding; puntos de cruce en coordenadas duplicadas enteras; unión de aristas en bucles cerrados; resolución determinista de sillas. | `Trace(mask, w, h)` |
| `ModelShapeExtractor.cs` (379 líneas) | Importación 3D y silueta: STL binario/ASCII, OBJ (caras con fan), GLB glTF 2.0 (chunks JSON/BIN, POSITION, índices u8/u16/u32, transforms de nodos, sin Draco). `RasterizeProjection`: eje Z/Y/X, rotación, ajuste con padding, relleno scanline de triángulos, cierre/apertura para poros; luego `ImageShapeExtractor.VectorizeMask`. | `ExtractFromFile`, `LoadMesh`, `LoadStl`, `LoadObj`, `LoadGlb`, `RasterizeProjection`; `TriMesh` |
| `CutterBuilder.cs` (510 líneas) | Núcleo del cortador. `BuildProfile`: perfil cerrado (D,Z) con filo recto/bisel exterior/interior/doble, reborde solo hacia fuera (superior o inferior), límites y diagnósticos. `PrepareBodyLoop`/`CollapseShortEdges`: si un raíl se autointersecta, colapsa aristas cortas progresivamente. Barrido por contorno → toroide estanco. Sello: placa = silueta interior offset `-(t/2 − overlap)` (Clipper2), triangulación y extrusión; relieves = ribbons de `DetailLines` (ancho `DetailWidthMm`), `Inflate(-0.15)` + `Intersect` contra placa, extrusión `[recess − detailH, recess + 0.35]`. Avisos de soportes según asa / `StampExportUpsideDown`. Asa puente: intersecciones con línea central, arco con esquinas redondeadas, tubo de 16 lados, pies embebidos. Validación final. | `Build`, `BuildProfile`, `ValidateRails`, `PrepareBodyLoop`, `CollapseShortEdges`, `BuildBridgeHandle`, `BuildClipperRegion`, `ClipperToPolygons`, `ValidateMesh` |
| `MeshBuilder.cs` (250 líneas) | Primitivas de malla estanca: `SweepClosedProfile` (perfil cerrado a lo largo de un contorno CCW con vectores miter, clamp 2,4), `SweepTube` (transporte paralelo, tapas en abanico), `ExtrudePolygons` (snapea a 0,001 mm, limpia duplicados/colineales, triangula con `Clipper.Triangulate`, tapas + paredes, `EnsureOutward`), `IsEdgeManifold`. | `SweepClosedProfile`, `SweepTube`, `ExtrudePolygons`, `IsEdgeManifold` |
| `PolygonOps.cs` (269 líneas) | Utilidades 2D: área, perímetro, centroide, bounds, point-in-polygon, Chaikin cerrado/abierto, RDP abierto/cerrado, resample, intersección estricta de segmentos, `IsSimplePolygon`, `BuildRibbon`, `RightNormal`, `MiterVector`. | ver nombres |
| `Exporters.cs` (99 líneas) | `ExportStl` (binario, 84 + 50·n bytes), `ExportObj`, `Export3Mf` (ZIP con `[Content_Types].xml`, `_rels/.rels`, `3D/3dmodel.model`, unidad milímetro, título escapado), `ForUpsideDownPrint`: rotación propia 180° alrededor de X `(x, minY+maxY−y, maxZ−z)` que conserva orientación y winding (no es espejo). | `ForUpsideDownPrint`, `ExportStl`, `ExportObj`, `Export3Mf` |
| `ProjectStore.cs` | `ProjectFile` (Version, SourceType, SourcePath, Config); JSON indentado con enums como string; `ProjectStore.Save/Load`; `AppPaths.DataDir` (`%LOCALAPPDATA%\Cortador3D`), `SettingsFile`, `ExportsDir` (`Documentos\Cortador3D\Exportaciones`). | `ProjectFile`, `ProjectStore`, `AppPaths` |
| `AiService.cs` | Asistente desacoplado y perezoso. El constructor **no** inicia nada; `InitializeAsync()` se llama bajo demanda. OpenCode local: descubre `opencode-cli.exe`, arranca `serve --hostname 127.0.0.1 --port <libre> --print-logs`, lee URL/contraseña de stdout, auth Basic `opencode:<pw>`, espera catálogo `/api/model`, elige un modelo rápido del catálogo (`opencode-go/gpt-5.6-luna` y respaldos), usa `POST /api/experimental/generate/text` con `{prompt, model}` (sin agente, sin herramientas; reintenta si el catálogo aún no está listo). `ListOpenCodeModelsAsync` lee el catálogo `/api/model` (visión, variantes) para el selector de Ajustes IA y la CLI. Modelo recomendado por defecto para geometría: `opencode-go/gpt-5.6-luna#low` (migración automática desde el antiguo `opencode/deepseek-v4.1-flash`). Proveedor alternativo OpenAI-compatible (`/chat/completions`, Bearer). Historial de 6 turnos local; `ParseReply` extrae bloque ```` ```cortador3d {...} ``` ```` y lo convierte en parche. Limpieza del servidor en `Dispose`. | `AiSettings`, `AiSettingsStore`, `AiOpenCodeModel`, `AiReply`, `AiService` (`SendAsync`, `InitializeAsync`, `ApplySettingsAsync`, `ListOpenCodeModelsAsync`, `DefaultGeometryModel`, `ResetConversation`, `ParseReply`, `TestOpenAiAsync`, `DiscoverOpenCodeCli`) |

### 3.5 Pruebas y herramientas

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Cortador3D.Tests/Cortador3D.Tests.csproj` | Consola `net9.0-windows`, `UseWPF=true`, referencia al proyecto de la app. |
| `tests/Cortador3D.Tests/Program.cs` (628 líneas) | Arnés de pruebas con `Run(nombre, test)`, utilidades `Assert`, generación de PNG sintéticos con WPF, escritura de STL/OBJ/GLB mínimos, 17 conjuntos (ver §6). Salida con código 0/1. |
| `tests/Cortador3D.Tests/SampleGenerator.cs` (200 líneas) | Genera las muestras `estrella.png`, `corazon.png`, `galleta.png` y `modelo_estrella.stl` con DrawingVisual/RenderTargetBitmap y STL binario. Se invoca con `Cortador3D.Tests.exe --generate-samples <carpeta>`. |

---

## 4. Mapa de la interfaz y comportamientos clave

- **Panel izquierdo:** cabecera con badge *Geometría por IA · OpenCode local*; tarjeta **Fuente** (estado vacío con arrastrar/soltar, botones Imagen/Modelo 3D, «Probar con un ejemplo»; estado cargado con miniatura, nombre, tipo, dimensiones, botón «Cambiar imagen/modelo» y «Regenerar geometría con IA»); las tarjetas de lectura local de imagen/proyección están ocultas; **Plantillas rápidas** (`Clásico`, `Con sello`, `Con asa`, `Mini`, `Sin reborde`); `TabControl` con pestañas `Forma / Perfil / Sello / Asa`.
- **Visor central:** toolbar con pestañas `Vista 3D / Contorno 2D`, pista de interacción, toggle `Rejilla`, botón `Centrar`; `CutterViewport` + `ContourPreview`; chips de estadísticas (`SizeChipText`, `TriChipText`, `VolumeChipText`, `WatertightText`); leyenda por regiones; botón **`Ver relieve`** (visible solo si hay triángulos `Detail` y vista 3D) que llama `Viewport3DControl.ViewFromBelow()` (pitch −68°, rejilla oculta); banner de error/avisos (`MessageBanner`) con cierre; overlay de onboarding (`EmptyOverlay`).
- **Barra inferior:** `Exportar STL` (primario), `3MF`, `OBJ`; `Nuevo`, `Abrir`, `Guardar proyecto`.
- **Panel IA derecho (390 px, colapsable):** cabecera con estado, contexto que ve el asistente (`AiContextText`), lista de mensajes (`AiMessagesPanel`), sugerencias rápidas, composer (`AiInputBox`), botón enviar. Estado inicial **«Asistente en espera»**; sin proceso OpenCode al arrancar. `ToggleAiPanel_Click` ajusta `AiColumn.Width` y `Toast.Margin`.
- **Ajustes IA (modal):** proveedor `OpenCode local` (selector con los modelos con visión del catálogo de OpenCode, botón Actualizar, modelo recomendado `opencode-go/gpt-5.6-luna#low` por defecto, ruta opcional de `opencode-cli.exe`, examinar, probar conexión) o `API compatible con OpenAI` (URL base, modelo, clave API en `PasswordBox`); estados de conexión y prueba.
- **Atajos:** `Ctrl+S` guardar, `Ctrl+O` abrir, `Ctrl+E` exportar STL, `Ctrl+I` importar imagen, `Ctrl+M` importar modelo, `F5` reconstruir; `Enter` envía chat, `Shift+Enter` salto de línea, `Escape` cierra modal.
- **Tema:** `BgBase #141519`, `BgPanel #191A1F`, `Accent #F5A524`, `Success #4CC38A`, `Danger #F26D6D`, `Ai #9B8CFF`; fuentes `Segoe UI Variable` + `Segoe MDL2 Assets` para iconos.

---

## 5. Argumentos de arranque y automatización

| Argumento | Efecto |
| --- | --- |
| `<archivo>` o `--sample <nombre>` | Carga una imagen/modelo o una muestra de `Assets\Samples` (`estrella.png`, `galleta.png`, `corazon.png`, `modelo_estrella.stl`). |
| `--preset classic\|stamp\|handle\|mini\|bare` | Aplica una plantilla tras cargar. |
| `--view 2d` | Selecciona `Contorno 2D`. |
| `--view-bottom` | Orienta la cámara bajo el filo (relieve del sello). |
| `--tab forma\|perfil\|sello\|asa` | Selecciona la pestaña de configuración. |
| `--ai-settings` | Abre el modal de Ajustes IA. |
| `--ai-send "<texto>"` | Espera a que la IA conecte (bajo demanda) y envía el mensaje. |
| `--ai-apply` | Aplica el parche devuelto por la IA (solo con `--ai-send`). |
| `--screenshot <png>` / `--delay <ms>` | Renderiza la ventana a PNG y cierra (uso de desarrollo). |

Los argumentos se procesan en `MainWindow_Loaded` (`MainWindow.xaml.cs`). No afectan al uso normal.

---

## 6. Pruebas (17/17)

Salida esperada de `Cortador3D.Tests.exe`:

1. `Perfil: estilos de filo y rebordes` — 16 combinaciones de `EdgeStyle` × `FlangePosition` × reborde; sin puntos duplicados; doble bisel por defecto deja filo de 0,8 mm.
2. `Barrido circular con reborde superior` — malla estanca, 88 × 88 × 18 mm, exporta STL.
3. `Barrido: reborde inferior, sin reborde` — alturas/grosores variables; sin reborde = 62 mm.
4. `Estrella con asa puente` — ángulos 0/45/90°, altura > 26 mm.
5. `Donut (hueco) con sello y relieve` — hueco preservado, regiones `Plate` y `Detail`.
6. `Sello: líneas de relieve dentro de la placa` — rebajes 2/4,5/12 mm y relieves 0,6/1,2/2,5 mm; nada bajo z=0; error controlado si la altura no alcanza.
7. `Imagen sintética: silueta + detalles` — line-art + donut alfa (hueco conservado).
8. `Muestras incluidas: clásico, sello, asa y Sobel` — `estrella`, `galleta`, `corazon`; sello con DarkLines y Sobel; combinación sello+asa.
9. `Sello automático (line art, icono relleno, ilustración)` — `DetailMode.Auto`; icono relleno no genera esqueleto interno; icono con emblema genera 4 trazos.
10. `Fondo automático (transparencia y fondo de color)` — icono pastel transparente (3821 mm²) y fondo turquesa (3817 mm²) con `BackgroundMode.Auto`.
11. `Sello: exportación boca abajo sin soportes` — rotación conserva volumen, apoya en z=0, placa hasta 15,5, relieve hasta 16,7 (+1,2 mm), filo arriba en z=20; avisos al desactivar giro o añadir asa.
12. `Modelo: proyección STL/OBJ/GLB` — esfera STL (75 mm), rombo OBJ, GLB mínimo; STL ida y vuelta.
13. `Exportación STL/OBJ/3MF` — tamaño STL exacto, 3MF válido con XML y título escapado.
14. `Proyecto: guardar y cargar` — round-trip de configuración, incluido `StampExportUpsideDown=false`.
15. `Casos límite y errores controlados` — forma vacía, parámetros extremos, parche IA con alias, imagen vacía.

Comando: `E:\Docs II\Cortador3D\tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe` (compilar antes con `dotnet build Cortador3D.sln`).

---

## 7. Datos, rutas y artefactos

| Ruta | Contenido |
| --- | --- |
| `src/Cortador3D/Assets/app.ico`, `app_icon_256.png` | Icono multirresolución (PNG-in-ICO) generado para la app. |
| `src/Cortador3D/Assets/Samples/` | `estrella.png`, `galleta.png`, `corazon.png`, `modelo_estrella.stl` (se copian a la salida con `PreserveNewest`). |
| `samples/` | Copia de las muestras para el usuario. |
| `docs/` | `captura-3d-ia.png`, `captura-principal.png`, `captura-2d-sello.png`, `captura-sello.png`, `captura-perfil.png`. |
| `dist/Cortador3D/` | Publicación self-contained: `Cortador3D.exe`, `Assets/`, `docs/`, `README.md`. |
| `dist/Cortador3D-Studio-1.0-win-x64.zip` | ZIP de `dist/Cortador3D`. |
| `Cortador3D Studio.lnk` | Acceso directo al ejecutable publicado. |
| `%LOCALAPPDATA%\Cortador3D\settings.json` | Ajustes de IA (proveedor, ruta CLI, URL/modelo/clave OpenAI-compatible). |
| `Documentos\Cortador3D\Exportaciones` | Carpeta inicial sugerida al exportar. |
| `*.cortador3d` | Proyecto JSON: `Version`, `SourceType` (`image`/`model`/`none`), `SourcePath`, `Config`. |
| `obj/`, `bin/`, `dist/`, `.vs/` | Generados; ignorados en `.gitignore` (excepto `dist/` que se publica manualmente). |

---

## 8. Invariantes y notas de mantenimiento

1. **IA solo para geometría/chat:** `AiCutterGeometry` llama a OpenCode local para obtener el SVG de geometría; `AiService` atiende el chat de parámetros. `CutterBuilder`, `MeshBuilder` y `Exporters` no deben llamar a IA ni a la red; `LoadSourceAsync`/`BuildNowAsync` usan el SVG cacheado y solo piden uno nuevo a `AiCutterGeometry` cuando no hay caché o se pulsa «Regenerar geometría con IA».
2. **Determinismo:** evitar aleatoriedad, tiempos o estado global en los servicios de geometría; mismas entradas → misma malla.
3. **Sello imprimible:** los relieves se modelan colgando de la placa (orientación de uso). Al exportar con `StampExportUpsideDown=true` y sin asa, `Exporters.ForUpsideDownPrint` aplica una **rotación propia** (no espejo) para que el relieve crezca desde la placa. No sustituir por negar solo Z (eso invertiría el dibujo). Con asa no se gira y se avisa de soportes.
4. **Mallas estancas:** `MeshBuilder.ExtrudePolygons` snapea a 0,001 mm, elimina duplicados/colineales y usa `Clipper.Triangulate`; las tapas y paredes comparten vértices exactos tras `Compact`. Cualquier cambio en triangulación debe pasar `ValidateMesh` (sin aristas abiertas/no manifold ni triángulos degenerados).
5. **Reborde solo hacia fuera:** el perfil (D,Z) de `BuildProfile` nunca extiende el reborde hacia el interior de la cookie; `PrepareBodyLoop` colapsa aristas cortas si un raíl se autointersecta (p. ej. puntas de estrella).
6. **Extracción desde cero:** `BuildNowAsync` re-extrae la forma desde el archivo en cada reconstrucción (no cachea `ShapeData`), de modo que todos los parámetros de imagen/modelo y del sello (incluidos detalles) surten efecto. `Dispose` del `ShapeData` no aplica; `CutterBuilder.Build` clona los `Loop2` antes de modificarlos.
7. **Auto heuristics:** `BackgroundMode.Auto` (transparencia ≥2% → Alpha; borde uniforme σ≤26 → Otsu si blanco/negro, si no CornerColor; borde complejo → Otsu por polaridad); `DetailMode.Auto` (proporción de oscuros en interior erosionado 0,12%–42% → DarkLines, si no EdgesSobel). Si se cambian umbrales, actualizar `TestAutoBackground`, `TestAutoStampModes` y `README.md`.
8. **WPF:** `MainWindow` usa `DataContext = _config`; los `SliderField` y `CheckBox` se enlazan TwoWay contra `CutterConfig`. Las llamadas a UI desde tareas de fondo se marshalean con `Dispatcher`. Las capturas internas usan `RenderTargetBitmap` sobre `WindowBorder`.
9. **AI perezosa:** `AiService` no arranca en el constructor; `EnsureAiStartedAsync` inicia la primera vez; el servidor privado se mata en `Dispose` (`Window_Closing` → `ShutdownAi`). Los errores de conexión se muestran como burbujas y no afectan a la generación.
10. **Publicación:** tras cambios de código, ejecutar tests, publicar con el comando de §9, copiar `README.md` y `docs/` a `dist\Cortador3D`, borrar el ZIP viejo y recrearlo; si cambia la ubicación, recrear el `.lnk`.
11. **Codificación:** todos los archivos de texto están en UTF-8; en PowerShell evitar `Get-Content | Set-Content` sin especificar UTF-8 para no dañar acentos.

---

## 9. Comandos

```powershell
Set-Location -LiteralPath 'E:\Docs II\Cortador3D'

# Compilar solución (app + tests)
dotnet build Cortador3D.sln

# Ejecutar pruebas (17 conjuntos)
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe'

# Ejecutar en desarrollo
dotnet run --project src\Cortador3D\Cortador3D.csproj

# Publicar ejecutable autocontenido
dotnet publish src\Cortador3D\Cortador3D.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist\Cortador3D

# Regenerar muestras (opcional; requiere los tests compilados)
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe' --generate-samples 'src\Cortador3D\Assets\Samples'

# Captura interna de la UI (desarrollo)
& 'src\Cortador3D\bin\Debug\net9.0-windows\Cortador3D.exe' --sample galleta.png --preset stamp --tab sello --view-bottom --screenshot "$env:TEMP\captura.png" --delay 8800
```

---

## 10. Inventario de archivos (excluye `bin/`, `obj/`, `dist/`)

| Archivo | Líneas | KB |
| --- | ---: | ---: |
| `.gitignore` | 8 | 0.1 |
| `Cortador3D.sln` | 35 | 1.9 |
| `README.md` | 165 | 16.1 |
| `PROJECT_INDEX.md` | este documento | — |
| `project-index.json` | índice máquina | — |
| `docs/captura-2d-sello.png` | — | 331.2 |
| `docs/captura-3d-ia.png` | — | 326.4 |
| `docs/captura-perfil.png` | — | 264.3 |
| `docs/captura-principal.png` | — | 326.4 |
| `docs/captura-sello.png` | — | 264.2 |
| `samples/corazon.png`, `estrella.png`, `galleta.png`, `modelo_estrella.stl` | — | 22.2 / 29.1 / 29.8 / 3.0 |
| `src/Cortador3D/app.manifest` | 24 | 1.1 |
| `src/Cortador3D/App.xaml` / `App.xaml.cs` | 12 / 10 | 0.5 / 0.2 |
| `src/Cortador3D/AssemblyInfo.cs` | 9 | 0.6 |
| `src/Cortador3D/Cortador3D.csproj` | 26 | 0.9 |
| `src/Cortador3D/MainWindow.xaml` | 715 | 77.8 |
| `src/Cortador3D/MainWindow.xaml.cs` | 1063 | 47.3 |
| `src/Cortador3D/MainWindow.Ai.cs` | 596 | 26.5 |
| `src/Cortador3D/MainWindow.Dev.cs` | 46 | 1.6 |
| `src/Cortador3D/Controls/ContourPreview.cs` | 163 | 10.0 |
| `src/Cortador3D/Controls/CutterViewport.xaml(.cs)` | 15 / 321 | 0.8 / 14.5 |
| `src/Cortador3D/Controls/ProfilePreview.cs` | 96 | 5.5 |
| `src/Cortador3D/Controls/SliderField.xaml(.cs)` | 32 / 101 | 2.3 / 5.3 |
| `src/Cortador3D/Models/CutterConfig.cs` | 347 | 17.5 |
| `src/Cortador3D/Models/Geometry.cs` | 228 | 8.6 |
| `src/Cortador3D/Services/AiService.cs` | 541 | 28.3 |
| `src/Cortador3D/Services/ContourTracer.cs` | 106 | 4.7 |
| `src/Cortador3D/Services/CutterBuilder.cs` | 517 | 25.7 |
| `src/Cortador3D/Services/Exporters.cs` | 117 | 6.6 |
| `src/Cortador3D/Services/ImageShapeExtractor.cs` | 503 | 24.0 |
| `src/Cortador3D/Services/MaskOps.cs` | 396 | 15.4 |
| `src/Cortador3D/Services/MeshBuilder.cs` | 250 | 10.7 |
| `src/Cortador3D/Services/ModelShapeExtractor.cs` | 379 | 19.4 |
| `src/Cortador3D/Services/PolygonOps.cs` | 269 | 10.3 |
| `src/Cortador3D/Services/ProjectStore.cs` | 65 | 2.3 |
| `src/Cortador3D/Themes/Theme.xaml` | 665 | 43.6 |
| `src/Cortador3D/Assets/app.ico`, `app_icon_256.png` | — | 30.2 / 17.8 |
| `src/Cortador3D/Assets/Samples/*` | — | 4 muestras |
| `tests/Cortador3D.Tests/Cortador3D.Tests.csproj` | 12 | 0.4 |
| `tests/Cortador3D.Tests/Program.cs` | 677 | 43.0 |
| `tests/Cortador3D.Tests/SampleGenerator.cs` | 200 | 11.0 |

> Las cifras exactas de líneas, bytes, símbolos y números de línea están en `project-index.json` (generado el 2026-12-16). Las líneas de la tabla son aproximadas para archivos modificados después de la generación del JSON.
