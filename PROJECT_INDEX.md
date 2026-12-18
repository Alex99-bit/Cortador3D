# Cortador3D Studio — Índice del proyecto

> Snapshot del código: **2026-12-18** (estructura refactorizada, versión 1.1.0) · Raíz: `E:\Docs II\Cortador3D` · Versión: **1.1.0**  
> La lógica se organiza en clases parciales por responsabilidad (UI, CLI, geometría y pruebas); el comportamiento público se mantiene. Nomenclatura de versiones: tag `vX.Y.Z`, release y ensamblados `X.Y.Z`.  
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
| Asistente IA | **Opcional y bajo demanda** (`MainWindow.Ai.cs` + `AiService*.cs`); solo chat/paramétricos |
| Pruebas | 17/17 correctas (`tests\Cortador3D.Tests`, consola, sin dependencias externas) |
| Generación IA | `AiCutterGeometry` (OpenCode local con visión) → SVG; `AiSvgShapeExtractor` → `ShapeData`; `CutterBuilder` → malla |
| Ejecutable publicado | `dist\Cortador3D\Cortador3D.exe` (~60 MB, self-contained single-file) |
| ZIP distribuible | `dist\Cortador3D-Windows-x64.zip` |
| Launcher publicado | `dist\Cortador3D-Launcher.exe` y `dist\checksums.txt` |
| Acceso directo | `Cortador3D Studio.lnk` → `dist\Cortador3D\Cortador3D.exe` |

**Invariante principal:** la geometría 2D se obtiene de la IA local (`AiCutterGeometry` → OpenCode, salida SVG) y `AiSvgShapeExtractor` la convierte en `ShapeData`; `CutterBuilder` / `MeshBuilder` / `Exporters` son deterministas y no referencian IA ni red. El antiguo pipeline heurístico local (`ImageShapeExtractor` / `ModelShapeExtractor`) ya no se usa en la generación por defecto.

---

## 2. Flujo de datos

```
Archivo (imagen / STL, OBJ, GLB) o prompt de texto
        │
        ▼
[MainWindow.LoadSourceAsync / GenerateFromPrompt_Click]
        │
        ├── Sin SVG en caché, «Regenerar» o edición por prompt
        │       └──► AiCutterGeometry.GenerateSvgAsync
        │                 • OpenCode local con visión (modelo recomendado y respaldos)
        │                 • opencode-cli run --format json; extrae el SVG diseñado
        │                 • reintento de detalles del sello si faltan trazos
        │
        └── SVG cacheado / guardado en el proyecto
                └──► AiSvgShapeExtractor.Extract
                          • paths, polígonos, círculos, elipses, rectángulos y transforms
                          • silueta y huecos en mm; detalles → DetailLines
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

**Disparadores de reconstrucción:** `MainWindow.Config_PropertyChanged` → `ScheduleBuild()` (DispatcherTimer 240 ms) → `BuildNowAsync()`, que **vuelve a interpretar el SVG cacheado** con la configuración actual y luego construye la malla (solo llama a `AiCutterGeometry` si no hay SVG válido). `_loadVersion` / `_buildVersion` descartan resultados obsoletos. El pipeline heurístico `ImageShapeExtractor` / `ModelShapeExtractor` queda como legacy para pruebas y herramientas, no para la generación por defecto.

---

## 3. Índice por módulo

### 3.1 Entrada y UI

| Archivo | Responsabilidad | Tipos / puntos clave |
| --- | --- | --- |
| `src/Cortador3D/App.xaml(.cs)` | Arranque WPF, fusión de `Themes/Theme.xaml`, `StartupUri=MainWindow.xaml`. | `App` |
| `src/Cortador3D/MainWindow.xaml` | Layout completo: barra de título personalizada (`WindowChrome`), panel izquierdo con pestañas **Forma / Perfil / Sello / Asa**, visor central 3D/2D, barra de exportación, panel IA, modal de Ajustes IA, toast, overlays de inicio/carga/avisos. | `SliderField` (×N), `ProfilePreview`, `CutterViewport`, `ContourPreview`, `ViewReliefButton`, `StampUpsideDownCheck`, `DetailModeCombo`, `BackgroundModeCombo`, `ModalOverlay`, `Toast` |
| `src/Cortador3D/MainWindow.xaml.cs` | Núcleo de la ventana: estado, arranque, argumentos, combos y disponibilidad de opciones. | `MainWindow` (partial), `SourceKind` |
| `src/Cortador3D/MainWindow.Build.cs` | Carga de fuentes, caché de geometría SVG, construcción debounced y actualización de estadísticas/leyenda. | `LoadSourceAsync`, `BuildNowAsync`, `ApplyResultToUi`, `UpdateStatsUi` |
| `src/Cortador3D/MainWindow.Source.cs` | Importación, ejemplos, regeneración IA, creación/edición por prompt, geometría guardada y plantillas. | `GenerateFromPrompt_Click`, `ApplyStoredGeometryAsync`, `ClearSource_Click`, `ApplyPreset` |
| `src/Cortador3D/MainWindow.Project.cs` | Exportación STL/3MF/OBJ (giro boca abajo) y guardar/abrir/nuevo proyecto. | `ExportWithDialog`, `SaveProject`, `LoadProjectAsync`, `NewProject_Click` |
| `src/Cortador3D/MainWindow.Ui.cs` | Barra del visor, banner/toast, drag & drop, cromo de ventana y contexto del proyecto. | `ShowBanner`, `ShowToast`, `HandleDrop`, `Window_KeyDown`, `BuildProjectContext` |
| `src/Cortador3D/MainWindow.Ai.cs` | Chat IA perezoso: conexión al primer uso, burbujas, sugerencias, aplicación de parches JSON al `CutterConfig`. | `EnsureAiStartedAsync`, `SendAiAsync`, `ApplyAiPatch`, `ClampConfigToUiRanges`, `UpdateAiStatusUi` |
| `src/Cortador3D/MainWindow.AiSettings.cs` | Modal de Ajustes IA y selector de modelos con visión de OpenCode. | `OpenAiSettings_Click`, `TestAi_Click`, `SaveAiSettings_Click`, `LoadOpenCodeModelsAsync` |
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

`Models/CutterOptions.cs` — enums con `[DisplayName]`, `OptionItem<T>` y `CutterOptionRanges` (rangos/pasos numéricos compartidos por UI, CLI y validación). `Models/CutterConfig.cs` — configuración observable y `ClampToUiRanges()`. `Models/CutterConfig.Mapping.cs` — `ApplyPartial` (alias/JSON/enums), `Clone`/`CopyFrom`, `ToContextDictionary` y evento `AppliedFromAi`.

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
| `ImageShapeExtractor.cs` + `.Details.cs` | Pipeline de imagen. `LoadBitmap` (decode WPF + escala máx. 1500 px). `BuildSilhouetteMask`: elige modo efectivo; `DetectAutomaticMode` → transparencia ≥2% = Alpha; borde uniforme (σ≤26) = Otsu luminancia si blanco/negro, distancia de color si es de color; borde complejo = Otsu con polaridad por brillo. `VectorizeMask`: `FillHoles` opcional, `ContourTracer.TraceSoft`, clasificación exterior/hueco y filtrado compartidos con `PolygonOps`, `ContourOps.SmoothSimplifyClosed`, ajuste exacto al ancho. `ExtractDetailLines`/`ChooseAutoDetailMode`: detección de líneas oscuras o bordes Sobel, erosión, componentes pequeños, Zhang-Suen, trazado, Chaikin, RDP. | `LoadBitmap`, `Extract`, `BuildSilhouetteMask`, `VectorizeMask`; `BitmapData` |
| `MaskOps.cs` | Procesamiento binario: Otsu (histogramas 256), dilatación/erosión separables, apertura/cierre, relleno de huecos por flood-fill, etiquetado de componentes compartido, eliminación de pequeños, Sobel, esqueleto Zhang-Suen, trazado de esqueleto 8-conexo a polilíneas. | `OtsuThreshold`, `OtsuFromHistogram`, `Dilate`, `Erode`, `OpenClose`, `FillHoles`, `RemoveSmallComponents`, `SobelMagnitude`, `Skeletonize`, `TraceSkeleton` |
| `ContourTracer.cs` | Marching squares sobre rejilla con padding y campo suavizado; enlace de bucles compartido (`LinkLoops`); resolución determinista de sillas. | `Trace(mask, w, h)`, `TraceSoft` |
| `ModelShapeExtractor.cs` + `.Loaders.cs` | `Loaders`: STL binario/ASCII, OBJ (caras con fan), GLB glTF 2.0 (chunks JSON/BIN, POSITION, índices u8/u16/u32, transforms de nodos, sin Draco). Núcleo: `ExtractFromFile`, `RasterizeProjection` (eje Z/Y/X, rotación, scanline) y llamada a `ImageShapeExtractor.VectorizeMask`. | `ExtractFromFile`, `LoadMesh`, `LoadStl`, `LoadObj`, `LoadGlb`, `RasterizeProjection`; `TriMesh` |
| `CutterBuilder.cs` + `.Profile.cs` / `.Handle.cs` / `.Clipper.cs` / `.Validation.cs` | Núcleo del cortador: construcción completa (cuerpo, placa/relieve del sello, asa y validación); perfil (D,Z) con biseles y reborde; preparación de raíles; asa puente; helpers Clipper2 (`BuildClipperRegion`, `ClipperToPolygons` sin búsqueda redundante) y validación estanca. | `Build`, `BuildProfile`, `PrepareBodyLoop`, `BuildBridgeHandle`, `BuildClipperRegion`, `ClipperToPolygons`, `ValidateMesh` |
| `MeshBuilder.cs` | Primitivas de malla estanca: `SweepClosedProfile`, `SweepTube`, `ExtrudePolygons` (limpieza de contornos y triangulación de tapas en helpers), `IsEdgeManifold`. | `SweepClosedProfile`, `SweepTube`, `ExtrudePolygons`, `IsEdgeManifold` |
| `PolygonOps.cs` | Utilidades 2D: área, perímetro, centroide, bounds, point-in-polygon, Chaikin, RDP, resample, intersecciones, `IsSimplePolygon`, `BuildRibbon`, `RightNormal`, `MiterVector`; helpers compartidos de bucles (`ClassifyContainment`, `RecomputeParents`, `FilterLoops`, `LoopBounds`). | ver nombres |
| `Exporters.cs` | `ExportStl`, `ExportObj`, `Export3Mf`, `Export` (despacho por formato), `ShouldFlipStampForExport` (regla compartida UI/CLI), `ForUpsideDownPrint` (rotación 180° en X que conserva winding). | `Export`, `ShouldFlipStampForExport`, `ForUpsideDownPrint` |
| `ProjectStore.cs` | `ProjectFile` (Version, SourceType, SourcePath, GeometrySvg, GeometrySummary, Config); JSON indentado con enums como string; `ProjectStore.Save/Load`; `AppPaths`. | `ProjectFile`, `ProjectStore`, `AppPaths` |
| `AiService.cs` + `.OpenCode.cs` / `AiModels.cs` / `OpenCodeServer.cs` | Asistente desacoplado y perezoso (`AiService.cs`), cliente OpenCode y catálogo de modelos (`AiService.OpenCode.cs`), ajustes/modelos/reply (`AiModels.cs`), proceso servidor privado reutilizable (`OpenCodeServer.cs`, parseo de URL/contraseña y parada segura) y log opcional (`AiLog.cs`). `ListOpenCodeModelsAsync` lee `/api/model`; `SendAsync` usa `generate/text` o `/chat/completions`. | `AiService`, `AiSettings`, `AiSettingsStore`, `AiOpenCodeModel`, `AiReply`, `OpenCodeServer` |
| `AiCutterGeometry.cs` + `.Prompt.cs` | Generación IA del SVG: candidatos de modelo con respaldo, ejecución de `opencode-cli run --format json` con timeout total/inactividad, extracción del SVG y reintento sin SVG. El prompt contractual se construye en `.Prompt.cs`; `StampDetailRetryPrompt` se comparte con UI/CLI. | `GenerateSvgAsync`, `DefaultGeometryModel` (en `AiService`), `StampDetailRetryPrompt` |

### 3.5 Pruebas y herramientas

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Cortador3D.Tests/Cortador3D.Tests.csproj` | Consola `net9.0-windows`, `UseWPF=true`, referencia al proyecto de la app. |
| `tests/Cortador3D.Tests/Program.cs` + `Tests.*.cs` | Arnés (`Run`, `Assert`, helpers Circle/Star/ShapeFromLoops) y 17 conjuntos separados por área: `Tests.Geometry.cs`, `Tests.Image.cs`, `Tests.ContourAndAi.cs`, `Tests.ModelExport.cs`. Salida con código 0/1. |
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
10. `Fondo automático (transparencia y fondo de color)` — icono pastel transparente (3862 mm²) y fondo turquesa (3862 mm²) con `BackgroundMode.Auto`.
11. `Contorno: suavidad, esquinas y presupuesto de vértices` — disco automático (159 vértices, error 0,123 mm), niveles low/high (24/386), 256 px (119); estrella girada 82° con punta a 0,11 mm.
12. `Geometría IA: SVG a cortador (silueta, huecos y relieve)` — SVG con 2 bucles (192 vértices) y 2 detalles → malla válida de 4176 triángulos.
13. `Sello: exportación boca abajo sin soportes` — rotación conserva volumen, apoya en z=0, placa hasta 15,5, relieve hasta 16,7 (+1,2 mm), filo arriba en z=20; avisos al desactivar giro o añadir asa.
14. `Modelo: proyección STL/OBJ/GLB` — esfera STL (75 mm), rombo OBJ, GLB mínimo; STL ida y vuelta.
15. `Exportación STL/OBJ/3MF` — tamaño STL exacto, 3MF válido con XML y título escapado.
16. `Proyecto: guardar y cargar` — round-trip de configuración y geometría SVG, incluido `StampExportUpsideDown=false`.
17. `Casos límite y errores controlados` — forma vacía, parámetros extremos, parche IA con alias, imagen vacía.

Comando: `E:\Docs II\Cortador3D\tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe` (compilar antes con `dotnet build Cortador3D.sln`).

---

## 7. Datos, rutas y artefactos

| Ruta | Contenido |
| --- | --- |
| `src/Cortador3D/Assets/app.ico`, `app_icon_256.png` | Icono multirresolución (PNG-in-ICO) generado para la app. |
| `src/Cortador3D/Assets/Samples/` | `estrella.png`, `galleta.png`, `corazon.png`, `modelo_estrella.stl` (se copian a la salida con `PreserveNewest`). |
| `samples/` | Copia de las muestras para el usuario. |
| `docs/` | `captura-3d-ia.png`, `captura-principal.png`, `captura-2d-sello.png`, `captura-sello.png`, `captura-perfil.png`. |
| `dist/Cortador3D/` | Publicación self-contained: `Cortador3D.exe`, `Assets/`, `docs/`, `README.md`, `LICENSE`. |
| `dist/Cortador3D-Windows-x64.zip` | ZIP de `dist/Cortador3D` (mismo nombre que el asset de release). |
| `dist/Cortador3D-Launcher.exe` | Launcher self-contained para Windows x64. |
| `dist/checksums.txt` | Sumas SHA-256 del ZIP y del launcher. |
| `Cortador3D Studio.lnk` | Acceso directo al ejecutable publicado. |
| `%LOCALAPPDATA%\Cortador3D\settings.json` | Ajustes de IA (proveedor, ruta CLI, URL/modelo/clave OpenAI-compatible). |
| `Documentos\Cortador3D\Exportaciones` | Carpeta inicial sugerida al exportar. |
| `*.cortador3d` | Proyecto JSON: `Version` (3), `SourceType` (`image`/`model`/`prompt`/`none`), `SourcePath`, `GeometrySvg`, `GeometrySummary`, `Config`. |
| `obj/`, `bin/`, `dist/`, `.vs/` | Generados; ignorados en `.gitignore` (excepto `dist/` que se publica manualmente). |

---

## 8. Invariantes y notas de mantenimiento

1. **IA solo para geometría/chat:** `AiCutterGeometry` llama a OpenCode local para obtener el SVG de geometría; `AiService` atiende el chat de parámetros. `CutterBuilder`, `MeshBuilder` y `Exporters` no deben llamar a IA ni a la red; `LoadSourceAsync`/`BuildNowAsync` usan el SVG cacheado y solo piden uno nuevo a `AiCutterGeometry` cuando no hay caché o se pulsa «Regenerar geometría con IA».
2. **Determinismo:** evitar aleatoriedad, tiempos o estado global en los servicios de geometría; mismas entradas → misma malla.
3. **Sello imprimible:** los relieves se modelan colgando de la placa (orientación de uso). Al exportar con `StampExportUpsideDown=true` y sin asa, `Exporters.ForUpsideDownPrint` aplica una **rotación propia** (no espejo) para que el relieve crezca desde la placa. No sustituir por negar solo Z (eso invertiría el dibujo). Con asa no se gira y se avisa de soportes.
4. **Mallas estancas:** `MeshBuilder.ExtrudePolygons` snapea a 0,001 mm, elimina duplicados/colineales y usa `Clipper.Triangulate`; las tapas y paredes comparten vértices exactos tras `Compact`. Cualquier cambio en triangulación debe pasar `ValidateMesh` (sin aristas abiertas/no manifold ni triángulos degenerados).
5. **Reborde solo hacia fuera:** el perfil (D,Z) de `BuildProfile` nunca extiende el reborde hacia el interior de la cookie; `PrepareBodyLoop` colapsa aristas cortas si un raíl se autointersecta (p. ej. puntas de estrella).
6. **SVG cacheado:** `BuildNowAsync` re-interpreta el SVG cacheado con `AiSvgShapeExtractor.Extract` en cada reconstrucción (no cachea `ShapeData`), de modo que todos los parámetros de contorno, sello y perfil surten efecto sin volver a llamar a OpenCode. Solo se pide un SVG nuevo si no existe caché, se pulsa «Regenerar geometría con IA» o se envía un prompt de edición. Los proyectos guardan `GeometrySvg`/`GeometrySummary` para reabrir el diseño sin regenerarlo; `CutterBuilder.Build` clona los `Loop2` antes de modificarlos.
7. **Auto heuristics:** `BackgroundMode.Auto` (transparencia ≥2% → Alpha; borde uniforme σ≤26 → Otsu si blanco/negro, si no CornerColor; borde complejo → Otsu por polaridad); `DetailMode.Auto` (proporción de oscuros en interior erosionado 0,12%–42% → DarkLines, si no EdgesSobel). Si se cambian umbrales, actualizar `TestAutoBackground`, `TestAutoStampModes` y `README.md`.
8. **WPF:** `MainWindow` usa `DataContext = _config`; los `SliderField` y `CheckBox` se enlazan TwoWay contra `CutterConfig`. Las llamadas a UI desde tareas de fondo se marshalean con `Dispatcher`. Las capturas internas usan `RenderTargetBitmap` sobre `WindowBorder`.
9. **AI perezosa:** `AiService` no arranca en el constructor; `EnsureAiStartedAsync` inicia la primera vez; el servidor privado se mata en `Dispose` (`Window_Closing` → `ShutdownAi`). Los errores de conexión se muestran como burbujas y no afectan a la generación.
10. **Publicación:** tras cambios de código, ejecutar tests, publicar app y launcher con el comando de §9, copiar `README.md`, `LICENSE` y `docs/` a `dist\Cortador3D`, recrear `dist\Cortador3D-Windows-x64.zip` y `dist\checksums.txt`, y borrar artefactos con nombres antiguos; si cambia la ubicación, recrear el `.lnk`.
11. **Codificación:** todos los archivos de texto están en UTF-8; en PowerShell evitar `Get-Content | Set-Content` sin especificar UTF-8 para no dañar acentos.
12. **Nomenclatura de versiones:** los tags usan `vX.Y.Z` (por ejemplo `v1.1.0`), las releases se titulan `Cortador3D Studio X.Y.Z`, los ensamblados usan `<Version>X.Y.Z</Version>` y los assets de release no llevan número de versión (`Cortador3D-Launcher.exe`, `Cortador3D-Windows-x64.zip`, `checksums.txt`). El workflow calcula `tag` y `version` a partir del tag para mantener la coherencia.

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

# Publicar ejecutable autocontenido (versión 1.1.0)
dotnet publish src\Cortador3D\Cortador3D.csproj -c Release -r win-x64 --self-contained true `
  -p:Version=1.1.0 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist\Cortador3D

# Publicar launcher autocontenido (versión 1.1.0)
dotnet publish src\Cortador3D.Launcher\Cortador3D.Launcher.csproj -c Release -r win-x64 --self-contained true `
  -p:Version=1.1.0 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o artifacts\launcher

# Regenerar muestras (opcional; requiere los tests compilados)
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe' --generate-samples 'src\Cortador3D\Assets\Samples'

# Captura interna de la UI (desarrollo)
& 'src\Cortador3D\bin\Debug\net9.0-windows\Cortador3D.exe' --sample galleta.png --preset stamp --tab sello --view-bottom --screenshot "$env:TEMP\captura.png" --delay 8800
```

---

## 10. Inventario de archivos (excluye `bin/`, `obj/`, `dist/`)

| Archivo | Líneas | KB |
| --- | ---: | ---: |
| `.gitattributes` | 2 | 0.1 |
| `.github/workflows/release.yml` | 89 | 3.3 |
| `.gitignore` | 40 | 0.4 |
| `AGENTS.md` | 71 | 4 |
| `Cortador3D.sln` | 49 | 3 |
| `docs/captura-2d-sello.png` | — | 331.2 |
| `docs/captura-3d-ia.png` | — | 319.7 |
| `docs/captura-perfil.png` | — | 264.3 |
| `docs/captura-principal.png` | — | 319.7 |
| `docs/captura-sello.png` | — | 264.2 |
| `LICENSE` | 89 | 4.2 |
| `project-index.json` | 809 | 19.6 |
| `README.md` | 275 | 17.4 |
| `samples/corazon.png` | — | 22.2 |
| `samples/estrella.png` | — | 29.1 |
| `samples/galleta.png` | — | 29.8 |
| `samples/modelo_estrella.stl` | — | 3 |
| `src/Cortador3D.Cli/Cortador3D.Cli.csproj` | 19 | 0.5 |
| `src/Cortador3D.Cli/Program.AiCommands.cs` | 139 | 5.8 |
| `src/Cortador3D.Cli/Program.cs` | 221 | 8.2 |
| `src/Cortador3D.Cli/Program.Helpers.cs` | 189 | 9.2 |
| `src/Cortador3D.Cli/Program.Options.cs` | 119 | 4.8 |
| `src/Cortador3D.Cli/Program.Output.cs` | 147 | 6.7 |
| `src/Cortador3D.Cli/Program.Pipeline.cs` | 313 | 15.6 |
| `src/Cortador3D.Launcher/Cortador3D.Launcher.csproj` | 16 | 0.5 |
| `src/Cortador3D.Launcher/GitHubReleaseClient.cs` | 116 | 5.4 |
| `src/Cortador3D.Launcher/LauncherForm.cs` | 271 | 10.1 |
| `src/Cortador3D.Launcher/LauncherInstaller.cs` | 202 | 10.1 |
| `src/Cortador3D.Launcher/Program.cs` | 92 | 3.3 |
| `src/Cortador3D/app.manifest` | 24 | 1.1 |
| `src/Cortador3D/App.xaml` | 12 | 0.5 |
| `src/Cortador3D/App.xaml.cs` | 13 | 0.2 |
| `src/Cortador3D/AssemblyInfo.cs` | 10 | 0.6 |
| `src/Cortador3D/Assets/app.ico` | — | 30.2 |
| `src/Cortador3D/Assets/app_icon_256.png` | — | 17.8 |
| `src/Cortador3D/Assets/Samples/corazon.png` | — | 22.2 |
| `src/Cortador3D/Assets/Samples/estrella.png` | — | 29.1 |
| `src/Cortador3D/Assets/Samples/galleta.png` | — | 29.8 |
| `src/Cortador3D/Assets/Samples/modelo_estrella.stl` | — | 3 |
| `src/Cortador3D/Controls/ContourPreview.cs` | 178 | 10 |
| `src/Cortador3D/Controls/CutterViewport.xaml` | 15 | 0.8 |
| `src/Cortador3D/Controls/CutterViewport.xaml.cs` | 332 | 13.9 |
| `src/Cortador3D/Controls/ProfilePreview.cs` | 99 | 5 |
| `src/Cortador3D/Controls/SliderField.xaml` | 32 | 2.3 |
| `src/Cortador3D/Controls/SliderField.xaml.cs` | 114 | 5.3 |
| `src/Cortador3D/Cortador3D.csproj` | 30 | 0.9 |
| `src/Cortador3D/MainWindow.Ai.cs` | 429 | 17.1 |
| `src/Cortador3D/MainWindow.AiSettings.cs` | 256 | 11.4 |
| `src/Cortador3D/MainWindow.Build.cs` | 468 | 20.4 |
| `src/Cortador3D/MainWindow.Dev.cs` | 48 | 1.6 |
| `src/Cortador3D/MainWindow.Project.cs` | 266 | 11.1 |
| `src/Cortador3D/MainWindow.Source.cs` | 311 | 12 |
| `src/Cortador3D/MainWindow.Ui.cs` | 262 | 11.5 |
| `src/Cortador3D/MainWindow.xaml` | 795 | 83.1 |
| `src/Cortador3D/MainWindow.xaml.cs` | 247 | 11.2 |
| `src/Cortador3D/Models/CutterConfig.cs` | 207 | 8.8 |
| `src/Cortador3D/Models/CutterConfig.Mapping.cs` | 183 | 7.6 |
| `src/Cortador3D/Models/CutterOptions.cs` | 112 | 4 |
| `src/Cortador3D/Models/CutterPresets.cs` | 87 | 3.7 |
| `src/Cortador3D/Models/Geometry.cs` | 239 | 8.2 |
| `src/Cortador3D/Services/AiCutterGeometry.cs` | 409 | 18.3 |
| `src/Cortador3D/Services/AiCutterGeometry.Prompt.cs` | 78 | 6.6 |
| `src/Cortador3D/Services/AiLog.cs` | 14 | 0.5 |
| `src/Cortador3D/Services/AiModels.cs` | 73 | 2.9 |
| `src/Cortador3D/Services/AiService.cs` | 316 | 16.4 |
| `src/Cortador3D/Services/AiService.OpenCode.cs` | 328 | 15.1 |
| `src/Cortador3D/Services/AiSvgShapeExtractor.cs` | 382 | 18.3 |
| `src/Cortador3D/Services/ContourOps.cs` | 206 | 7.4 |
| `src/Cortador3D/Services/ContourTracer.cs` | 249 | 10 |
| `src/Cortador3D/Services/CutterBuilder.Clipper.cs` | 65 | 2.5 |
| `src/Cortador3D/Services/CutterBuilder.cs` | 193 | 10.3 |
| `src/Cortador3D/Services/CutterBuilder.Handle.cs` | 78 | 3.7 |
| `src/Cortador3D/Services/CutterBuilder.Profile.cs` | 281 | 12.7 |
| `src/Cortador3D/Services/CutterBuilder.Validation.cs` | 37 | 1.7 |
| `src/Cortador3D/Services/Exporters.cs` | 125 | 6.6 |
| `src/Cortador3D/Services/ImageShapeExtractor.cs` | 339 | 15.1 |
| `src/Cortador3D/Services/ImageShapeExtractor.Details.cs` | 104 | 4.8 |
| `src/Cortador3D/Services/MaskOps.cs` | 396 | 14.5 |
| `src/Cortador3D/Services/MeshBuilder.cs` | 264 | 10.5 |
| `src/Cortador3D/Services/ModelShapeExtractor.cs` | 141 | 6.2 |
| `src/Cortador3D/Services/ModelShapeExtractor.Loaders.cs` | 265 | 13.8 |
| `src/Cortador3D/Services/OpenCodeServer.cs` | 134 | 4.4 |
| `src/Cortador3D/Services/PolygonOps.cs` | 378 | 13.5 |
| `src/Cortador3D/Services/ProjectStore.cs` | 84 | 3 |
| `src/Cortador3D/Themes/Theme.xaml` | 694 | 43.6 |
| `tests/Cortador3D.Tests/Cortador3D.Tests.csproj` | 15 | 0.4 |
| `tests/Cortador3D.Tests/Program.cs` | 115 | 4.8 |
| `tests/Cortador3D.Tests/SampleGenerator.cs` | 211 | 11 |
| `tests/Cortador3D.Tests/Tests.ContourAndAi.cs` | 215 | 14.5 |
| `tests/Cortador3D.Tests/Tests.Geometry.cs` | 128 | 7.2 |
| `tests/Cortador3D.Tests/Tests.Image.cs` | 305 | 17.3 |
| `tests/Cortador3D.Tests/Tests.ModelExport.cs` | 183 | 11.3 |

> Inventario actualizado el 2026-12-18 tras la refactorización (clases parciales y nuevos archivos). `project-index.json` se regeneró en la versión 1.1.0 con el inventario, símbolos y pruebas actuales.
