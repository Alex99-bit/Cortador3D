# Cortador3D Studio

Aplicación nativa de escritorio para Windows que convierte una **imagen** o un **modelo 3D** en un **cortador de galletas listo para imprimir en 3D**, con todas las opciones del cortador, vista previa 3D/2D en vivo, exportación en STL/3MF/OBJ y un **asistente de IA integrado opcional** que se conecta con OpenCode.

> **La generación de cortadores es 100 % local y determinista: no depende de IA ni de Internet.** La silueta, el sello y la malla se calculan con algoritmos geométricos en tu PC. El asistente IA es solo un chat de ayuda y no se inicia hasta que lo usas.

![Vista principal con asistente IA](docs/captura-3d-ia.png)

| Contorno 2D con sello | Sello visto desde abajo («Ver relieve») | Perfil y sección de pared |
| --- | --- | --- |
| ![Vista 2D](docs/captura-2d-sello.png) | ![Sello desde abajo](docs/captura-sello.png) | ![Perfil](docs/captura-perfil.png) |

---

## 1. Inicio rápido

- **Ejecutable listo para usar:** `dist\Cortador3D\Cortador3D.exe` (autocontenido, Windows x64; no requiere instalar .NET).
- **Código fuente:** `src\Cortador3D` (.NET 9, WPF) y `tests\Cortador3D.Tests`.
- **Ejemplos:** `samples\` (`estrella.png`, `galleta.png`, `corazon.png`, `modelo_estrella.stl`). La app los lleva también en `Assets\Samples` para el botón «Probar con un ejemplo».

Pasos básicos:

1. Arrastra una imagen (PNG, JPG, BMP, GIF, TIFF) o un modelo 3D (STL, OBJ, GLB) a la ventana, o pulsa **Imagen** / **Modelo 3D** / **Probar con un ejemplo**.
2. Ajusta la forma, el perfil, el sello y el asa en el panel izquierdo. La malla se regenera automáticamente.
3. Cambia entre **Vista 3D** y **Contorno 2D**.
4. Pulsa **Exportar STL**, **3MF** u **OBJ**. Los archivos se guardan en milímetros por defecto en `Documentos\Cortador3D\Exportaciones`.
5. Guarda el proyecto con **Guardar proyecto** (`*.cortador3d`) para conservar fuente y parámetros.

> En la vista 3D: arrastra con el botón izquierdo para orbitar, rueda para zoom, clic derecho o central para desplazar y doble clic para centrar. Si orbitas **por debajo** del plano de corte (o pulsas **Ver relieve** cuando el sello tiene dibujo), la rejilla se oculta y ves los relieves del sello; pulsa **Centrar** para volver a la vista normal.

---

## 2. Qué incluye

### Generación local sin IA

Todo el camino desde la fuente hasta el archivo imprimible es geometría y procesamiento de imagen clásicos, ejecutados en segundo plano en tu equipo:

1. **Imagen → máscara:** detección automática de fondo (transparencia, fondo uniforme blanco/negro/de color o foto), umbralizado Otsu o manual y limpieza morfológica.
2. **Máscara → contorno en mm:** marching squares, clasificación de huecos, Chaikin, Douglas-Peucker adaptado a la resolución y ajuste al tamaño.
3. **Contorno → cortador:** barrido de un perfil cerrado (pared, filo, bisel y reborde) con validación de autointersecciones; placa del sello y relieves con Clipper2; asa como tubo barrido.
4. **Salida:** malla estanca validada (aristas abiertas, no manifold, triángulos degenerados, volumen) y exportada a STL/3MF/OBJ.

No hay modelos generativos, red neuronal ni petición a servidores en este proceso: la misma entrada y los mismos parámetros producen siempre la misma malla. El panel del asistente IA está desacoplado; ni siquiera arranca un proceso de OpenCode hasta que envías un mensaje al chat o pruebas la conexión en Ajustes de IA.

### Fuentes

- **Imágenes:** extracción de silueta (marching squares), suavizado Chaikin, simplificación adaptada a la resolución, relleno de huecos, inversión, limpieza de ruido y filtrado de islas pequeñas.
  - Modos de fondo: **Automático** (por defecto: detecta transparencia, fondos uniformes de cualquier color y fondos complejos), oscuro sobre claro, claro sobre oscuro, transparencia (canal alfa) y quitar color de fondo (esquinas).
  - Umbral automático (Otsu) o manual.
  - Detección de líneas interiores para el sello: **Automático** (por defecto: elige **Líneas oscuras** para dibujos de líneas o contornos y **Bordes (Sobel)** para siluetas rellenas, iconos transparentes o ilustraciones a color), **Líneas oscuras**, **Bordes (Sobel)** o **Sin relieve**. Las líneas se adelgazan a esqueleto de 1 px, se convierten en cordones de grosor configurable y se recortan contra la placa.
- **Modelos 3D:** STL (binario y ASCII), OBJ y GLB (glTF 2.0 binario con transformaciones de nodos; sin Draco). La silueta se obtiene rasterizando la proyección de todos los triángulos y trazando su contorno. Eje de proyección (Z/Y/X), resolución y giro en el plano configurables.

### Opciones del cortador

| Bloque | Opciones |
| --- | --- |
| **Forma** | Ancho de la figura (30–160 mm), suavizado (0–4), simplificación (0,02–0,50 mm), área mínima de isla, conservar solo la figura principal, invertir, rellenar huecos. |
| **Imagen** | Modo de fondo (Automático / oscuro sobre claro / claro sobre oscuro / transparencia / quitar color), umbral automático Otsu, umbral manual 0–255, limpieza de ruido (0–4 px). |
| **Modelo 3D** | Eje de proyección, resolución 128–1024 px, giro 0–180°. |
| **Perfil** | Altura del cortador (8–45 mm), grosor de pared (0,8–4 mm), estilo de filo (recto, bisel exterior, bisel interior, doble bisel), ancho y alto del bisel, reborde exterior activable, posición (superior/inferior), ancho (0,5–8 mm) y grosor (0,8–6 mm). Diagrama de sección en vivo. |
| **Sello** | Activar placa y relieve, altura del rebaje (1–15 mm), grosor de placa (0,8–4 mm), **Exportar boca abajo (sin soportes)**, origen del relieve (Automático / líneas oscuras / Sobel / sin relieve), umbral de detalle, altura (0,4–3 mm), grosor de líneas (0,8–4 mm), margen a la pared, simplificación de líneas. |
| **Asa** | Sin asa o puente arqueado, altura (5–35 mm), grosor (3–12 mm), orientación (0–180°) y anclaje en la pared. |
| **Plantillas** | Clásico, Con sello, Con asa, Mini y Sin reborde. |

### Vista previa y salida

- **Visor 3D WPF** con iluminación que sigue a la cámara, rejilla adaptativa, materiales por región (cuerpo, placa, relieve, asa), botón **Ver relieve** para mirar el sello desde abajo y estadísticas en vivo (tamaño, triángulos, volumen, peso aproximado en PLA macizo, estanqueidad).
- **Contorno 2D** acotado (ancho × alto), con huella del reborde, banda de pared, placa del sello y relieves.
- **Exportación:** STL binario, 3MF (unidades en milímetros, nombre y metadatos) y OBJ. Los cortadores con sello y relieve se giran 180° al exportar (opción **Exportar boca abajo**, activada por defecto) para que el relieve se imprima sin soportes; el archivo se llama `…_boca_abajo`.
- **Validación de malla:** cada pieza se comprueba (aristas abiertas, no manifold, triángulos degenerados, volumen) antes de exportar.
- **Proyectos** `*.cortador3d` en JSON legible con fuente y todos los parámetros.

---

## 3. Asistente IA conectado a OpenCode

El panel derecho es un chat integrado que conoce el contexto actual del proyecto (fuente, figura, parámetros JSON, estadísticas, avisos y errores) y puede **aplicar cambios** sobre el cortador.

- **Bajo demanda:** el asistente aparece como «Asistente en espera» y no arranca ningún proceso ni servidor al abrir la aplicación. Se conecta la primera vez que envías un mensaje, pulsas una sugerencia o pruebas la conexión en Ajustes de IA. La generación del cortador nunca lo necesita.
- **Conexión local (recomendado):** al usarlo por primera vez, la app detecta la instalación de OpenCode (`%APPDATA%\ai.opencode.desktop\cli\<versión>\opencode-cli.exe`), arranca un servidor privado en `127.0.0.1` con contraseña aleatoria y usa el catálogo integrado de modelos (normalmente `opencode/deepseek-v4.1-flash`). No necesita claves API. El servidor se cierra al salir de la app.
- **Sin herramientas:** las consultas usan `/api/experimental/generate/text`, una generación puntual con el modelo indicado. El asistente no ejecuta herramientas, no lee archivos del equipo y no modifica nada por su cuenta. La imagen y la malla del cortador tampoco se envían al modelo: solo se comparte el resumen de parámetros y estadísticas descrito arriba.
- **Cambios aplicables:** cuando pides algo como «hazlo más alto y añade un asa», el asistente responde con una frase y un bloque `cortador3d` con los parámetros que cambian. La app lo convierte en un botón **Aplicar N cambios**; al pulsarlo se actualizan los controles, se regenera la malla y se valida.
- **Memoria breve:** se recuerdan los últimos 6 intercambios de la conversación; se reinicia al cargar otra fuente o proyecto.
- **Alternativa:** en ⚙ **Ajustes de IA** puedes cambiar a una **API compatible con OpenAI** (URL base, modelo y clave) para usar OpenAI, OpenRouter, LM Studio u Ollama con `/v1`. La configuración se guarda en `%LOCALAPPDATA%\Cortador3D\settings.json`.
- **Prueba de conexión** y **Reconectar** disponibles en Ajustes de IA.

Para más detalles del protocolo usado: [documentación de la API de OpenCode](https://opencode.ai/docs/build/api/) y [permisos](https://opencode.ai/docs/permissions/).

---

## 4. Compilar, ejecutar y probar

Requisitos: Windows 10/11 x64 y SDK de .NET 9.

```powershell
# Compilar y ejecutar en desarrollo
dotnet build src\Cortador3D\Cortador3D.csproj
dotnet run --project src\Cortador3D\Cortador3D.csproj

# Pruebas (15 conjuntos: perfiles, barridos, sello, asa, imágenes y muestras, sello automático, fondo automático, exportación boca abajo, STL/OBJ/GLB, exportación, proyectos, errores)
dotnet run --project tests\Cortador3D.Tests\Cortador3D.Tests.csproj

# Publicar ejecutable autocontenido de un solo archivo
dotnet publish src\Cortador3D\Cortador3D.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist\Cortador3D
```

Dependencias NuGet: **Clipper2 2.0.0** (offset, booleanos, triangulación; licencia Boost 1.0). El resto es .NET/WPF nativo.

### Estructura

```
Cortador3D/
├─ src/Cortador3D/
│  ├─ MainWindow.xaml(.cs)      Interfaz, estado del proyecto, exportación
│  ├─ MainWindow.Ai.cs          Chat, aplicación de cambios y ajustes de IA
│  ├─ MainWindow.Dev.cs         Capturas internas y espera de IA para automatización
│  ├─ Controls/                 SliderField, CutterViewport (3D), ContourPreview, ProfilePreview
│  ├─ Models/                   CutterConfig, geometría, resultados
│  ├─ Services/
│  │  ├─ ImageShapeExtractor.cs  Máscara, Otsu, contornos, detalles, esqueleto
│  │  ├─ ModelShapeExtractor.cs  STL/OBJ/GLB, proyección y rasterización
│  │  ├─ MaskOps.cs              Morfología, componentes, Zhang-Suen, trazado de esqueleto
│  │  ├─ ContourTracer.cs        Marching squares con enlaces exactos
│  │  ├─ CutterBuilder.cs        Perfil, barrido, placa/relieve, asa, validación
│  │  ├─ MeshBuilder.cs          Barrido de perfil/tubo y extrusión con agujeros
│  │  ├─ Exporters.cs            STL, 3MF, OBJ
│  │  ├─ AiService.cs            OpenCode local + API compatible OpenAI
│  │  └─ ProjectStore.cs         Proyectos y rutas
│  ├─ Themes/Theme.xaml          Tema oscuro, estilos y plantillas
│  └─ Assets/                    Icono y muestras
├─ tests/Cortador3D.Tests/       Pruebas de consola y generador de muestras
├─ docs/                        Capturas
├─ samples/                     Muestras para probar
└─ dist/Cortador3D/             Publicación autocontenida
```

### Cómo se construye la geometría (resumen)

1. **Fuente → máscara:** umbralizado/Otsu (imagen) o rasterización de triángulos proyectados (modelo).
2. **Máscara → contornos en mm:** marching squares → clasificación exterior/hueco por paridad de contención → Chaikin → Douglas-Peucker adaptado a la resolución → ajuste exacto al ancho objetivo.
3. **Cortador:** cada contorno (y cada hueco) se barre con un perfil cerrado en (desplazamiento lateral, z) que incluye pared, filo con bisel y reborde exterior. El resultado es un toroide estanco por contorno; las esquinas muy agudas se simplifican automáticamente si el reborde fuese a solaparse.
4. **Sello:** el modo Automático decide entre líneas oscuras y bordes Sobel según la proporción de píxeles oscuros dentro de la silueta erosionada. La placa es la silueta interior desplazada hacia dentro (Clipper2, unión con la pared) y extruida; los relieves son cordones alrededor de las líneas de detalle, recortados contra la placa y extruidos hacia la masa. Al exportar con **boca abajo**, la malla se rota 180° alrededor de X (rotación real, no espejo) para que el relieve crezca hacia arriba desde la placa.
5. **Asa:** tubo barrido sobre un puente arqueado con pies embebidos en la pared superior.
6. **Validación:** aristas abiertas/no manifold, triángulos degenerados y volumen.

---

## 5. Consejos de impresión

- **Filo:** doble bisel de 0,4–0,6 mm por lado y 1,2–1,5 mm de alto; deja un filo de 0,4–0,8 mm que corta masa con muy poca presión.
- **Pared:** 1,6–2,4 mm con boquilla de 0,4 mm (4–6 líneas). Aumenta a 3 mm si el cortador es grande.
- **Altura:** 15–20 mm para galletas; 20–25 mm si lleva asa o sello.
- **Reborde:** 2,5–4 mm de ancho y 1,6–2,2 mm de grosor en la parte superior.
- **Sello:** placa de 1,6–2 mm, rebaje 3,5–5 mm, relieve 1,0–1,4 mm de alto y 1,4–1,8 mm de ancho. Deja **Exportar boca abajo** activado: el archivo se gira 180° y en el slicer se ve con el filo hacia arriba y el reborde de agarre apoyado en la cama; se imprime así, con el relieve creciendo hacia arriba desde la placa y sin soportes (la placa es un puente interior; en figuras de más de 70–80 mm valora más grosor de placa). Después se le da la vuelta al cortador para usarlo. Si añades un asa, el archivo no se gira (el asa quedaría en la cama) y el relieve necesitará soportes de árbol bajo la placa.
- **Orientación:** sin sello, el STL/3MF se exporta con el filo en `z = 0`, la pared creciendo en `+Z` y centrado en XY. Con sello y relieve, el archivo `…_boca_abajo` se exporta en la orientación de impresión girada 180° descrita arriba.
- Si un parámetro no cabe (reborde demasiado ancho en un hueco estrecho, sello más alto que el cortador, etc.), la app muestra un aviso claro y **no exporta** una malla inválida.

---

## 6. Notas y límites conocidos

- Formatos de imagen: los que decodifica WPF (PNG, JPG, BMP, GIF, TIFF). No se carga WebP/HEIC sin convertirlo antes.
- Modelos: STL/OBJ/GLB sin compresión Draco y sin texturas (solo geometría). El `.gltf` con recursos externos no está soportado; usa `.glb`.
- La extracción de detalles para el sello es 2D (modo automático, líneas oscuras o bordes sobre la imagen); no genera relieves a partir de la profundidad de un modelo 3D. Un icono o silueta totalmente liso no tiene dibujo interior que estampar: la app lo avisa y genera solo la placa, o puedes forzar Sobel si el dibujo está en los bordes.
- El sello no se espeja: el relieve se coloca bajo la placa en las mismas coordenadas XY que la vista superior, de modo que al presionar sobre la masa el dibujo queda en la orientación correcta. Visto directamente desde abajo (botón «Ver relieve») se ve como el negativo del sello, igual que la cara de goma de un tampón.
- El peso mostrado es una estimación con PLA macizo (1,24 g/cm³); el peso real impreso con paredes y relleno será menor.
- La conexión OpenCode usa el modelo integrado disponible en el catálogo local; si tu instalación no expone ninguno, la app lo indica y puedes configurar una API compatible con OpenAI.
- En modo de desarrollo existen argumentos de automatización (`--sample`, `--preset`, `--view`, `--view-bottom`, `--tab`, `--ai-send`, `--ai-apply`, `--screenshot`, `--delay`) usados para generar las capturas; no afectan al uso normal.
