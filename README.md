# Cortador3D Studio

Aplicación nativa de escritorio para Windows que convierte **imágenes** o **modelos 3D** en **cortadores de galletas imprimibles en 3D** (STL, 3MF y OBJ), con soporte opcional de sello en relieve y asa tipo puente.

La generación es **100 % local, determinista y sin IA ni red**. El asistente de IA es opcional, se inicia solo bajo demanda y nunca interviene en la geometría.

![Vista principal de Cortador3D Studio](docs/captura-principal.png)

| Sello en vista 3D | Contorno 2D con sello |
| --- | --- |
| ![Sello 3D](docs/captura-sello.png) | ![Contorno 2D](docs/captura-2d-sello.png) |

## Características

- **Entrada flexible**
  - Imágenes: PNG, JPG, BMP, GIF, TIFF.
  - Modelos 3D: STL (binario/ASCII), OBJ y GLB (glTF 2.0).
- **Extracción de silueta**
  - Detección automática de fondo (transparencia, fondo claro/oscuro o de color), umbral Otsu y limpieza morfológica.
  - Trazado de contornos con marching squares, suavizado Chaikin, simplificación RDP y ajuste exacto a milímetros.
  - Detección automática de detalles del sello (líneas oscuras o bordes Sobel + esqueletización Zhang-Suen).
- **Perfil configurable**
  - Altura de corte, grosor de pared, estilos de filo (recto, bisel exterior/interior, doble bisel).
  - Reborde opcional superior o inferior, siempre hacia fuera.
- **Sello en relieve**
  - Placa y relieves generados con operaciones booleanas (Clipper2).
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
- Para ejecutar la versión publicada (`dist/Cortador3D/Cortador3D.exe`) no se necesita instalar .NET: es un ejecutable self-contained de un solo archivo.

## Inicio rápido

### Ejecutar la versión publicada

```powershell
.\dist\Cortador3D\Cortador3D.exe
```

También puedes usar el acceso directo `Cortador3D Studio.lnk` o descargar `dist\Cortador3D-Studio-1.0-win-x64.zip`.

### Compilar y ejecutar desde el código

```powershell
dotnet build Cortador3D.sln
dotnet run --project src\Cortador3D\Cortador3D.csproj
```

### Uso básico

1. Arrastra una imagen o un modelo 3D a la ventana, o usa los botones **Imagen / Modelo 3D**.
2. Ajusta la forma, el perfil, el sello y el asa en las pestañas del panel izquierdo.
3. Revisa el resultado en **Vista 3D** o **Contorno 2D**; usa **Ver relieve** para inspeccionar el sello desde abajo.
4. Exporta en **STL**, **3MF** u **OBJ** y guarda el proyecto si quieres seguir editándolo después.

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

## Asistente IA (opcional)

El asistente se conecta solo cuando lo usas por primera vez; no se lanza ningún proceso ni petición de red al arrancar.

- **OpenCode local**: descubre `opencode-cli.exe`, inicia un servidor local privado y usa el modelo configurado.
- **API compatible con OpenAI**: URL base, modelo y clave API configurables desde el modal de Ajustes IA.

El asistente únicamente propone cambios de parámetros (parches JSON sobre `CutterConfig`); la generación de mallas siempre es local y determinista.

## Pruebas

El proyecto incluye un arnés de consola con 15 conjuntos de pruebas (perfiles, barridos, asa, sello, extracción de imagen, modelo STL/OBJ/GLB, exportadores, proyectos y casos límite).

```powershell
dotnet build Cortador3D.sln
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe'
```

Salida esperada: código de salida `0` con las 15 pruebas correctas.

Para regenerar las muestras incluidas:

```powershell
& 'tests\Cortador3D.Tests\bin\Debug\net9.0-windows\Cortador3D.Tests.exe' --generate-samples 'src\Cortador3D\Assets\Samples'
```

## Publicar un ejecutable autocontenido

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
│  ├─ MainWindow.xaml(.cs)      # UI, estado, carga, exportación y proyectos
│  ├─ MainWindow.Ai.cs          # Chat IA perezoso y ajustes
│  ├─ MainWindow.Dev.cs         # Utilidades de desarrollo (capturas)
│  ├─ Models/                   # CutterConfig, geometría, malla y resultados
│  ├─ Services/                 # Extracción, geometría, malla, exportadores, IA
│  ├─ Controls/                 # Visor 3D, contorno 2D, perfil, sliders
│  ├─ Themes/                   # Tema oscuro y estilos WPF
│  └─ Assets/                   # Iconos y muestras
├─ tests/Cortador3D.Tests/      # Arnés de pruebas y generador de muestras
├─ samples/                     # Muestras para el usuario
├─ docs/                        # Capturas de pantalla
├─ dist/                        # Publicación Windows x64 y ZIP
├─ PROJECT_INDEX.md             # Índice técnico del proyecto
└─ project-index.json           # Índice legible por máquina
```

### Mapa de servicios

| Servicio | Responsabilidad |
| --- | --- |
| `ImageShapeExtractor` / `MaskOps` / `ContourTracer` | Imagen → máscara → contornos y líneas de detalle |
| `ModelShapeExtractor` | STL/OBJ/GLB → proyección rasterizada → contornos |
| `CutterBuilder` | Perfil, barrido, placa y relieves del sello, asa y validación |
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
2. Ejecuta `dotnet build Cortador3D.sln` y las 15 pruebas.
3. Mantén la generación local y determinista: no añadas red ni IA en `ImageShapeExtractor`, `ModelShapeExtractor`, `CutterBuilder`, `MeshBuilder`, `Exporters`, `LoadSourceAsync` ni `BuildNowAsync`.
4. Consulta `PROJECT_INDEX.md` para conocer los invariantes técnicos del proyecto.
