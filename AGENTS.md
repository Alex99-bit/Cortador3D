# Cortador3D — Guía rápida para agentes

CLI para generar cortadores de galletas (STL/3MF/OBJ) a partir de imágenes o modelos 3D.

La geometría 2D la diseña la IA conectada (**OpenCode local**): puede crear desde un prompt, analizar una imagen/modelo y devolver un SVG, o editar un SVG existente con otro prompt. La app interpreta ese SVG y lo convierte en malla 3D. La generación local heurística de imagen ya no se usa en `generate`/`inspect`.

## Compilar

```powershell
dotnet build Cortador3D.sln
```

Ejecutable CLI:

```powershell
.\src\Cortador3D.Cli\bin\Debug\net9.0-windows\cortador3d-cli.exe
```

## Flujo recomendado

1. Descubrir parámetros, rangos y enums:

```powershell
cortador3d-cli options --json
```

2. Inspeccionar una fuente sin escribir archivos:

```powershell
cortador3d-cli inspect -i ruta\imagen.png --json
```

3. Generar y exportar desde una fuente o un prompt de texto:

```powershell
cortador3d-cli generate -i ruta\imagen.png -o salida\cortador.stl --preset stamp --set TargetWidthMm=85 --json
```

4. Crear desde texto, refinar una fuente o modificar un SVG existente:

```powershell
cortador3d-cli generate -i ruta\imagen.png --ai "Simplifica la silueta y marca solo ojos y boca" -o salida\cortador.stl --svg-out salida\geometria.svg --json
cortador3d-cli generate --ai "Un gato sentado con ojos y bigotes sencillos para el sello" --preset stamp -o salida\gato.stl --json
cortador3d-cli generate --svg salida\geometria.svg --ai "Acorta la cola y añade dos estrellas" -o salida\cortador_v2.stl --json
cortador3d-cli generate -i ruta\imagen.png --svg salida\geometria.svg -o salida\cortador.stl --json
```

## Convenciones para agentes

- Usar siempre `--json`: éxito → `{ "ok": true, ... }`, error → `{ "ok": false, "error": "...", "errorType": "usage|runtime" }`.
- Códigos de salida: `0` éxito, `2` error de uso/parámetros, `1` error de ejecución.
- Orden de configuración: `--config` → `--preset` → `--set` → generación del SVG por IA → conversión/exportación.
- `--set` acepta cualquier propiedad de `CutterConfig` o alias en español/inglés; parámetro desconocido devuelve error de uso.
- `generate`/`inspect` requieren OpenCode local configurado (por defecto modelo `opencode-go/gpt-5.6-luna#low`, con visión; ~10 s). Opciones: `--ai-provider opencode`, `--ai-model <proveedor/modelo[#variante]>`, `--ai-cli`, `--ai-timeout` (120 s por defecto, aborta si la IA no responde en 60 s). Si el modelo configurado no está disponible en OpenCode, la app prueba automáticamente modelos de respaldo.
- `ai-models --vision-only --json` lista los modelos ofrecidos por OpenCode (clave `proveedor/modelo`, nombre, si admiten visión, variantes y cuál es el recomendado).
- `--ai "<texto>"` crea geometría desde texto si no hay fuente, adapta una fuente o modifica el SVG de `--svg`; el comando `ai` aparte sirve para sugerencias de parámetros.
- La conversión SVG → malla 3D es local y determinista; la IA solo produce el SVG de geometría 2D (silueta + detalles).
- Salida JSON relevante: `output`, `format`, `flippedForPrint`, `sizeBytes`, `geometrySource` (`ai-opencode-svg` o `svg-file`), `svgOut`, `ai.text`, `config`, `shape` (loops, vértices, huecos, trazos), `mesh` (triángulos, dimensiones, volumen, watertight), `diagnostics` y `elapsedMs`.

## Comandos

| Comando | Descripción |
| --- | --- |
| `generate` | Genera geometría desde texto/fuente, modifica un SVG con prompts o convierte un SVG; exporta el cortador. |
| `inspect` | Pide la geometría a la IA, construye la malla y devuelve estadísticas sin exportar. |
| `ai` | Devuelve texto, parche y configuración resultante de una instrucción en lenguaje natural (parámetros). |
| `ai-models` (`models`) | Lista los modelos de OpenCode disponibles (`--vision-only` filtra los que admiten imágenes). |
| `options` | Lista parámetros, tipos, valores por defecto, rangos y enums. |
| `presets` | Lista plantillas (`classic`, `stamp`, `handle`, `mini`, `bare`). |
| `version` | Muestra la versión (`1.1.0`). |

Ver `README.md` para la documentación completa.
