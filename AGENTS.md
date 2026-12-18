# Cortador3D — Guía rápida para agentes

CLI para generar cortadores de galletas (STL/3MF/OBJ) a partir de imágenes o modelos 3D.

La geometría 2D la diseña la IA conectada (**OpenCode local con visión**): el agente devuelve un SVG con la silueta y los detalles, y la app lo interpreta y convierte en malla 3D. La generación local heurística de imagen ya no se usa en `generate`/`inspect` (solo se puede aportar un SVG ya hecho con `--svg`).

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

3. Generar y exportar (la IA de OpenCode diseña la silueta y los detalles en SVG; tarda ~20–30 s):

```powershell
cortador3d-cli generate -i ruta\imagen.png -o salida\cortador.stl --preset stamp --set TargetWidthMm=85 --json
```

4. Instrucción adicional para la IA que diseña la geometría (opcional) o reutilizar un SVG ya generado:

```powershell
cortador3d-cli generate -i ruta\imagen.png --ai "Simplifica la silueta y marca solo ojos y boca" -o salida\cortador.stl --svg-out salida\geometria.svg --json
cortador3d-cli generate -i ruta\imagen.png --svg salida\geometria.svg -o salida\cortador.stl --json
```

## Convenciones para agentes

- Usar siempre `--json`: éxito → `{ "ok": true, ... }`, error → `{ "ok": false, "error": "...", "errorType": "usage|runtime" }`.
- Códigos de salida: `0` éxito, `2` error de uso/parámetros, `1` error de ejecución.
- Orden de configuración: `--config` → `--preset` → `--set` → generación del SVG por IA → conversión/exportación.
- `--set` acepta cualquier propiedad de `CutterConfig` o alias en español/inglés; parámetro desconocido devuelve error de uso.
- `generate`/`inspect` requieren OpenCode local configurado (por defecto modelo `opencode-go/gpt-5.6-luna#low`, con visión; ~10 s). Opciones: `--ai-provider opencode`, `--ai-model <proveedor/modelo[#variante]>`, `--ai-cli`, `--ai-timeout` (120 s por defecto, aborta si la IA no responde en 60 s). Si el modelo configurado no está disponible en OpenCode, la app prueba automáticamente modelos de respaldo.
- `ai-models --vision-only --json` lista los modelos ofrecidos por OpenCode (clave `proveedor/modelo`, nombre, si admiten visión, variantes y cuál es el recomendado).
- `--ai "<texto>"` es una instrucción adicional para la IA de geometría; el comando `ai` aparte sirve para sugerencias de parámetros.
- La conversión SVG → malla 3D es local y determinista; la IA solo produce el SVG de geometría 2D (silueta + detalles).
- Salida JSON relevante: `output`, `format`, `flippedForPrint`, `sizeBytes`, `geometrySource` (`ai-opencode-svg` o `svg-file`), `svgOut`, `ai.text`, `config`, `shape` (loops, vértices, huecos, trazos), `mesh` (triángulos, dimensiones, volumen, watertight), `diagnostics` y `elapsedMs`.

## Comandos

| Comando | Descripción |
| --- | --- |
| `generate` | Pide la geometría a la IA (o usa `--svg`) y exporta el cortador. |
| `inspect` | Pide la geometría a la IA, construye la malla y devuelve estadísticas sin exportar. |
| `ai` | Devuelve texto, parche y configuración resultante de una instrucción en lenguaje natural (parámetros). |
| `ai-models` (`models`) | Lista los modelos de OpenCode disponibles (`--vision-only` filtra los que admiten imágenes). |
| `options` | Lista parámetros, tipos, valores por defecto, rangos y enums. |
| `presets` | Lista plantillas (`classic`, `stamp`, `handle`, `mini`, `bare`). |

Ver `README.md` para la documentación completa.
