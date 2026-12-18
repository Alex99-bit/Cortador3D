# Cortador3D Studio

Aplicación nativa de escritorio para Windows que convierte **imágenes** o **modelos 3D** en **cortadores de galletas imprimibles en 3D** (STL, 3MF y OBJ), con soporte opcional de sello en relieve y asa tipo puente.

La **geometría 2D la diseña la IA conectada** (OpenCode local con visión): el modelo analiza la fuente y devuelve un SVG con la silueta y los detalles; la aplicación interpreta ese SVG y construye/exporta la malla 3D localmente de forma determinista (perfil, pared, filo, reborde, sello y asa). El pipeline heurístico local de lectura de imagen ya no se usa para generar cortadores.

![Vista principal de Cortador3D Studio](docs/captura-principal.png)

| Sello en vista 3D | Contorno 2D con sello |
| --- | --- |
| ![Sello 3D](docs/captura-sello.png) | ![Contorno 2D](docs/captura-2d-sello.png) |

## Características

- **Entrada flexible**
  - Imágenes: PNG, JPG, BMP, GIF, TIFF.
  - Modelos 3D: STL (binario/ASCII), OBJ y GLB (glTF 2.0).
- **Geometría diseñada por IA (SVG)**
  - La IA conectada (OpenCode local con visión) analiza la imagen o modelo y responde con un SVG: grupo `silhouette` (silueta y huecos) y grupo `detail` (líneas para el relieve del sello).
  - En **Diseño con prompt** puedes crear un cortador desde una descripción de texto, o modificar la geometría actual por iteraciones; también puedes combinar el prompt con una imagen/modelo de referencia.
  - La app interpreta el SVG (paths, polígonos, círculos, elipses, rectángulos y transformaciones simples) y lo convierte en contornos en milímetros.
  - **Control del detalle del contorno**: suavizado con preservación de esquinas, simplificación adaptativa por curvatura y presupuesto manual de vértices.
  - Ajuste exacto a milímetros y redondeo automático de zonas cóncavas estrechas para que quepan la pared y el reborde.
  - Botón **Regenerar geometría con IA** en la app para pedir un nuevo diseño de la fuente actual; los ajustes de perfil/sello/asa se recalculan al instante sobre el SVG cacheado sin volver a llamar a la IA.
- **Perfil configurable**
  - Altura de corte, grosor de pared, estilos de filo (recto, bisel exterior/interior, doble bisel).
  - Reborde opcional superior o inferior, siempre hacia fuera.
- **Sello en relieve**
  - Placa y relieves generados con operaciones booleanas (Clipper2).
  - Los prompts de sello priorizan trazos reconocibles, separados y con grosor imprimible; si faltan detalles, la app solicita una revisión del SVG antes de construir la malla.
  - Exportación «boca abajo» lista para imprimir sin soportes cuando no hay asa.
- **Asa puente opcional** con altura, diámetro y ángulo configurables.
- **Visor 3D interactivo y plano 2D acotado**, con previsualización viva del perfil.
- **Validación de malla**: mallas estancas, sin aristas abiertas, no manifold ni triángulos degenerados.
- **Exportación** a STL binario, 3MF y OBJ en milímetros.
- **Proyectos** guardables y editables en JSON (`.cortador3d`).
- **Plantillas rápidas**: Clásico, Con sello, Con asa, Mini, Sin reborde.
- **Asistente IA opcional** (OpenCode local o API compatible con OpenAI) que propone cambios de parámetros mediante parches JSON.
- **Tema oscuro** con interfaz en español.

## Requisitos

- Windows 10/11 (x64).
- [.NET 9 SDK](https://dotnet.microsoft.com/) para compilar desde código fuente.
- **OpenCode local** instalado y conectado (con un modelo con visión; por defecto se usa `opencode-go/gpt-5.6-luna#low`, el más rápido y preciso en las pruebas locales: ~10 s). En **Ajustes IA** puedes elegir el modelo desde una lista con los modelos con visión que ofrece tu OpenCode, o escribir el identificador `proveedor/modelo[#variante]` que diseñará la geometría. La app y la CLI descubren `opencode-cli.exe` automáticamente o usan la ruta configurada en Ajustes IA / `--ai-cli`.
- Para ejecutar la versión publicada (`dist/Cortador3D/Cortador3D.exe`) no se necesita instalar .NET, pero sí OpenCode local para generar la geometría con IA.

## Inicio rápido

### Instalar con el launcher (recomendado)

```powershell
.\Cortador3D-Launcher.exe
```

Descarga `Cortador3D-Launcher.exe` desde [Releases](https://github.com/Alex99-bit/Cortador3D/releases) y ejecútalo. La primera vez, el launcher se instala en tu perfil de Windows, crea un acceso directo en el menú Inicio y descarga la última versión de Cortador3D Studio. En las siguientes ejecuciones comprueba si hay actualizaciones y te permite instalarlas antes de abrir la aplicación. La descarga se verifica con SHA-256 y cada versión se instala en una carpeta separada para no interrumpir una versión que ya esté abierta.

El launcher necesita Internet para instalar o buscar actualizaciones. Si no hay conexión, puedes abrir la última versión instalada. También puedes buscar actualizaciones desde el propio launcher.

### Ejecutar manualmente sin launcher

Descarga el paquete `Cortador3D-Windows-x64.zip` desde [Releases](https://github.com/Alex99-bit/Cortador3D/releases), descomprímelo y ejecuta `Cortador3D.exe`. Esta opción no instala ni actualiza automáticamente la aplicación.

### Compilar y ejecutar desde el código

```powershell
dotnet build Cortador3D.sln
dotnet run --project src\Cortador3D\Cortador3D.csproj
```

### Uso básico

1. Arrastra una imagen/modelo 3D o describe la forma en **Diseño con prompt** para crear un cortador desde cero.
2. Escribe cambios en el mismo cuadro para editar el SVG actual (por ejemplo, «simplifica el contorno y añade ojos y una sonrisa al sello»).
3. Ajusta la forma, el perfil, el sello y el asa; revisa el resultado en **Vista 3D** o **Contorno 2D**.
4. Exporta en **STL**, **3MF** u **OBJ** y guarda el proyecto; la geometría SVG queda incluida para continuar editándola después.

### Atajos de teclado

| Atajo | Acción |
| --- | --- |
| `Ctrl+S` | Guardar proyecto |
| `Ctrl+O` | Abrir proyecto |
| `Ctrl+E` | Exportar STL |
| `Ctrl+I` | Importar imagen |
| `Ctrl+M` | Importar modelo 3D |
| `F5` | Reconstruir |
| `Enter` / `Shift+Enter` | Enviar mensaje / salto de línea en el chat |
| `Escape` | Cerrar modal |

## Argumentos de línea de comandos

| Argumento | Efecto |
| --- | --- |
| `<archivo>` o `--sample <nombre>` | Carga una imagen/modelo o una muestra incluida (`estrella.png`, `galleta.png`, `corazon.png`, `modelo_estrella.stl`). |
| `--preset classic\|stamp\|handle\|mini\|bare` | Aplica una plantilla tras cargar. |
| `--view 2d` | Selecciona el contorno 2D. |
| `--view-bottom` | Orienta la cámara bajo el filo (relieve del sello). |
| `--tab forma\|perfil\|sello\|asa` | Selecciona la pestaña de configuración. |
| `--ai-settings` | Abre el modal de Ajustes IA. |
| `--ai-send "<texto>"` | Envía un mensaje al asistente (conexión bajo demanda). |
| `--ai-apply` | Aplica el parche devuelto por la IA (junto con `--ai-send`). |
| `--screenshot <png>` / `--delay <ms>` | Captura la ventana a PNG y cierra (uso de desarrollo). |

## Interfaz CLI (para agentes y automatización)

El proyecto incluye una CLI (`src/Cortador3D.Cli`) pensada para que cualquier agente o script pueda inspeccionar parámetros, generar cortadores y exportarlos sin abrir la interfaz gráfica. `generate` e `inspect` usan **la misma IA conectada** (OpenCode local) para diseñar la geometría en SVG; la app solo interpreta el SVG y construye/exporta la malla.

```powershell
dotnet build Cortador3D.sln
$cli = '.\src\Cortador3D.Cli\bin\Debug\net9.0-windows\cortador3d-cli.exe'
& $cli options --json
```

Comandos:

| Comando | Uso |
| --- | --- |
| `generate` (`build`, `make`) | Pide a la IA el SVG de la geometría y lo convierte/exporta a STL, 3MF u OBJ. |
| `inspect` (`analyze`) | Pide a la IA el SVG, construye la malla y devuelve estadísticas sin escribir archivos. |
| `ai` | Pide a la IA un parche de parámetros en lenguaje natural (sin generar malla). |
| `ai-models` (`models`) | Lista los modelos ofrecidos por OpenCode, sus variantes y si admiten visión (`--vision-only`). |
| `options` (`params`) | Devuelve en JSON todos los parámetros, tipos, valores por defecto, rangos y valores de enums. |
| `presets` | Lista las plantillas rápidas (`classic`, `stamp`, `handle`, `mini`, `bare`). |
| `version` | Muestra la versión. |

Opciones principales de `generate` / `inspect`:

- `-i, --input <archivo>`: imagen (PNG/JPG/BMP/GIF/TIFF) o modelo (STL/OBJ/GLB); también se acepta como argumento posicional. En `generate` es opcional si se proporciona `--ai` o `--svg`.
- `-o, --output <archivo>` y `-f, --format <stl|3mf|obj>`.
- `-c, --config <archivo>`: proyecto `.cortador3d` o JSON plano con parámetros de `CutterConfig`.
- `-p, --preset <tag>`: plantilla rápida.
- `-s, --set Parametro=valor`: sobrescribe cualquier parámetro (repetible; se aplica antes de pedir el SVG a la IA).
- `--ai "<instrucción>"`: crea desde texto si no hay fuente; con imagen/modelo la usa como referencia; combinado con `--svg` modifica ese SVG.
- `--svg <archivo>`: convierte localmente un SVG existente; combinado con `--ai` lo usa como geometría base para editar.
- `--svg-out <archivo>`: guarda el SVG que ha generado la IA.
- `--project-out <archivo>`: guarda el proyecto `.cortador3d` con la configuración usada.
- `--json`: salida JSON estructurada (recomendada para agentes); los errores también salen como JSON con `ok: false`.
- `--allow-invalid`: exporta aunque la malla no pase la validación de estanqueidad.

Opciones de IA de geometría: `--ai-provider opencode`, `--ai-model <proveedor/modelo[#variante]>` (por defecto `opencode-go/gpt-5.6-luna#low`), `--ai-cli <ruta>` y `--ai-timeout <segundos>` (120 por defecto; la generación aborta si el modelo no responde en 60 s). Si el modelo configurado no está disponible, se prueban automáticamente modelos de respaldo. `ai-models --vision-only --json` devuelve el catálogo de OpenCode. La geometría con IA requiere OpenCode local con visión; no usa el proveedor OpenAI-compatible de solo texto.

Orden de aplicación de la configuración: `--config` → `--preset` → `--set` → generación del SVG por IA → conversión/exportación.

Ejemplos:

```powershell
# Generar con sello y parámetros concretos (la IA diseña la silueta y los detalles)
& $cli generate -i samples\estrella.png --preset stamp `
  --set TargetWidthMm=85 --set WallThicknessMm=2.2 `
  -o out\estrella_sello.stl --svg-out out\estrella.svg --project-out out\estrella.cortador3d --json

# Inspeccionar sin exportar
& $cli inspect -i samples\galleta.png --set CutHeightMm=20 --json

# Instrucción adicional para la IA que diseña la geometría
& $cli generate -i samples\estrella.png --ai "Simplifica la silueta y marca solo ojos y boca" -o out\estrella_ai.stl --json

# Crear desde una descripción de texto, sin imagen
& $cli generate --ai "Un gato sentado, con orejas puntiagudas y ojos sencillos para estampar" --preset stamp -o out\gato.stl --svg-out out\gato.svg --json

# Modificar un SVG previo con otro prompt (la IA conserva el resto del diseño)
& $cli generate --svg out\gato.svg --ai "Haz la cola más corta y añade bigotes al sello" -o out\gato_v2.stl --svg-out out\gato_v2.svg --json

# Reutilizar un SVG ya generado por la IA (sin volver a llamar a OpenCode)
& $cli generate -i samples\estrella.png --svg out\estrella.svg -o out\estrella.stl --json

# Pedir a la IA una propuesta de parámetros (chat de configuración)
& $cli ai "Activa el sello y añade un asa puente" --json
```

> La IA solo diseña la geometría 2D en SVG. La construcción de la malla 3D (pared, filo, reborde, sello, asa), la validación de estanqueidad y la exportación se hacen localmente a partir de ese SVG.

## Asistente y generación con IA

- **Generación y edición de geometría (OpenCode local)**: puede crear un SVG desde texto, analizar una fuente adjunta o modificar el SVG actual con prompts posteriores. Para editar, la geometría actual se envía como base y se pide conservar todo lo que no se solicite cambiar. El modelo debe admitir imágenes cuando haya una fuente visual. Por defecto se usa el modelo recomendado (`opencode-go/gpt-5.6-luna#low`); en **Ajustes IA** puedes elegir cualquier otro del catálogo.
- **Chat de parámetros**: el panel lateral usa la conexión OpenCode local (o una API compatible con OpenAI configurada en Ajustes IA) para recomendar ajustes de impresión y proponer parches JSON sobre `CutterConfig`.
- La generación de geometría con IA requiere el proveedor **OpenCode local**; el proveedor OpenAI-compatible de solo texto se mantiene para el chat de parámetros. El prompt evita completar rasgos ambiguos; el conversor descarta contornos autointersectados y trazos de detalle fuera de la silueta o sobre huecos.

## Pruebas

El proyecto incluye un arnés de consola con 17 conjuntos de pruebas (perfiles, barridos, asa, sello, extracción de imagen, contorno y presupuesto de vértices, conversión de SVG IA a cortador, modelo STL/OBJ/GLB, exportadores, proyectos y casos límite).

```powershell
dotnet build Cortador3D.sln
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe'
```

Salida esperada: código de salida `0` con las 17 pruebas correctas.

Para regenerar las muestras incluidas:

```powershell
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe' --generate-samples 'src\Cortador3D\Assets\Samples'
```

## Publicar una release

Las versiones siguen el formato `vX.Y.Z` en el tag de Git (por ejemplo, `v1.1.0`) y `X.Y.Z` en el nombre de la release (`Cortador3D Studio 1.1.0`), en `<Version>` de los proyectos y en la versión de ensamblado. Los archivos publicados no llevan número de versión.

Al crear y subir un tag con formato `vX.Y.Z` (por ejemplo, `v1.1.0`), GitHub Actions compila la solución y publica estos archivos en GitHub Releases:

- `Cortador3D-Launcher.exe`: launcher auto-instalable para Windows x64.
- `Cortador3D-Windows-x64.zip`: aplicación autocontenida que descarga el launcher.
- `checksums.txt`: sumas SHA-256 de los dos archivos.

El launcher consulta la última release estable del repositorio. La aplicación y el launcher se ejecutan sin instalar .NET.

## Publicar manualmente un ejecutable autocontenido

```powershell
dotnet publish src\Cortador3D\Cortador3D.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist\Cortador3D
```

## Estructura del proyecto

```text
Cortador3D/
├─ src/Cortador3D/
│  ├─ MainWindow.xaml(.cs)      # UI, estado, argumentos y opciones
│  ├─ MainWindow.Build.cs       # Carga de fuentes, caché SVG y construcción 3D
│  ├─ MainWindow.Source.cs      # Importación, prompts, ejemplos y plantillas
│  ├─ MainWindow.Project.cs     # Exportación y proyectos .cortador3d
│  ├─ MainWindow.Ui.cs          # Visor, banner, toasts y drag & drop
│  ├─ MainWindow.Ai.cs          # Chat IA perezoso
│  ├─ MainWindow.AiSettings.cs  # Ajustes IA y selector de modelos
│  ├─ MainWindow.Dev.cs         # Utilidades de desarrollo (capturas)
│  ├─ Models/                   # CutterConfig, geometría, malla, plantillas y resultados
│  ├─ Services/                 # Geometría IA (SVG), malla, exportadores, IA, legacy local
│  ├─ Controls/                 # Visor 3D, contorno 2D, perfil, sliders
│  ├─ Themes/                   # Tema oscuro y estilos WPF
│  └─ Assets/                   # Iconos y muestras
├─ src/Cortador3D.Cli/          # CLI para agentes y automatización (cortador3d-cli.exe)
├─ src/Cortador3D.Launcher/     # Launcher Windows: releases, descarga verificada y actualizaciones
├─ tests/Cortador3D.Tests/      # Arnés de pruebas y generador de muestras
├─ .github/workflows/release.yml # Compilación y publicación automática al subir tags v*
├─ samples/                     # Muestras para el usuario
├─ docs/                        # Capturas de pantalla
├─ dist/                        # Publicación Windows x64 y ZIP
├─ PROJECT_INDEX.md             # Índice técnico del proyecto
└─ project-index.json           # Índice legible por máquina
```

### Mapa de servicios

| Servicio | Responsabilidad |
| --- | --- |
| `AiCutterGeometry` | Ejecuta el agente OpenCode local (fuente adjunta) y obtiene el SVG diseñado por IA |
| `AiSvgShapeExtractor` | SVG de la IA → contornos, huecos, detalles y ajuste a mm |
| `CutterBuilder` | Perfil, barrido, placa y relieves del sello, asa y validación |
| `ImageShapeExtractor` / `ModelShapeExtractor` (legacy) | Pipeline heurístico local anterior; ya no se usa en la generación por defecto de la app/CLI |
| `MeshBuilder` / `PolygonOps` | Primitivas de malla estanca y utilidades 2D |
| `Exporters` | Exportación STL / OBJ / 3MF y rotación para impresión boca abajo |
| `ProjectStore` | Guardado/carga de proyectos `.cortador3d` y rutas de la app |
| `AiService` | Asistente opcional (OpenCode local o API compatible con OpenAI) |

## Licencia

Este proyecto se publica bajo la **Licencia de Uso Personal de Cortador3D 1.0** (ver [`LICENSE`](LICENSE)).

Resumen:

- ✅ Puedes usar, estudiar, modificar y compartir el proyecto con fines **personales**, de aprendizaje y experimentación.
- ✅ Puedes aportar mejoras al proyecto (issues, pull requests, forks personales).
- ❌ **No** se permite uso comercial.
- ❌ **No** se permite su uso en negocios, empresas, actividades profesionales ni como parte de productos o servicios de pago.

> Nota: al incluir la restricción de uso no comercial, esta licencia es *source-available* y no cumple la definición de «open source» de la OSI. Se distribuye así de forma intencionada para favorecer el aprendizaje y la experimentación sin uso comercial.

Para cualquier uso comercial o empresarial, ponte en contacto con el autor.

## Contribuciones

Las contribuciones son bienvenidas. Antes de enviar un pull request:

1. Abre un issue describiendo el cambio o problema.
2. Ejecuta `dotnet build Cortador3D.sln` y las 17 pruebas.
3. La geometría 2D se obtiene por IA (SVG de OpenCode local); mantén la construcción de malla, validación y exportación (`CutterBuilder`, `MeshBuilder`, `Exporters`) deterministas y sin llamadas de red/IA.
4. Consulta `PROJECT_INDEX.md` para conocer los invariantes técnicos del proyecto.
