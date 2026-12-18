using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Cli;

internal static partial class Program
{
    // ------------------------------------------------------------------ output helpers
    private static double Round(double value, int digits = 3) => Math.Round(value, digits);

    private static void PrintJson(object value) => Console.WriteLine(JsonSerializer.Serialize(value, JsonOut));

    private static void WriteError(string? command, string message, string code, bool json)
    {
        if (json)
        {
            PrintJson(new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["command"] = command,
                ["error"] = message,
                ["errorType"] = code
            });
        }
        else
        {
            Console.Error.WriteLine("ERROR: " + message);
        }
    }

    private static void PrintHelp(string? command)
    {
        string cmd = (command ?? "").Trim().ToLowerInvariant();
        if (cmd is "generate" or "build" or "make" or "export")
        {
            Console.WriteLine("""
Uso: cortador3d-cli generate [--input <archivo> | --ai "<descripción>"] --output <archivo> [opciones]

Genera un cortador desde una imagen/modelo, desde una descripción de texto o a
partir de un SVG existente. La IA de OpenCode crea o modifica la geometría SVG;
la aplicación la convierte localmente a STL/3MF/OBJ.

Opciones principales:
  -i, --input <archivo>      Imagen/modelo opcional en generate; también posicional.
  -o, --output <archivo>     Archivo de salida; por defecto se usa <entrada>_cortador o cortador.<formato>.
  -f, --format <stl|3mf|obj> Formato de salida (si falta se deduce de la extensión; por defecto stl).
  -c, --config <archivo>     Proyecto .cortador3d o JSON plano con parámetros de CutterConfig.
  -p, --preset <nombre>      classic | stamp | handle | mini | bare.
  -s, --set <Parametro=valor> Sobrescribe cualquier parámetro (repetible; se aplica antes de la IA).
      --ai "<instrucción>"   Crea desde texto, refina la fuente o modifica el SVG indicado.
      --svg <archivo>        Convierte un SVG; si se combina con --ai, lo modifica con ese prompt.
      --svg-out <archivo>    Guarda el SVG que ha generado la IA.
      --project-out <archivo> Guarda también el proyecto .cortador3d usado.
      --name <título>        Título para el archivo 3MF.
      --allow-invalid        Exporta aunque la malla no pase la validación de estanqueidad.
      --json                 Salida JSON para agentes/scripts.

IA de geometría (OpenCode local con herramientas):
      --ai-provider opencode  --ai-model <proveedor/modelo[#variante]>  --ai-cli <ruta>
      --ai-timeout <segundos>   (120 por defecto; aborta si no hay respuesta en 60 s)
      Modelo recomendado por defecto: opencode-go/gpt-5.6-luna#low
      Lista los modelos disponibles con: cortador3d-cli ai-models --vision-only --json

Ejemplos:
  cortador3d-cli generate -i samples/estrella.png -p stamp -o out/estrella.stl --json
  cortador3d-cli generate -i samples/galleta.png --set TargetWidthMm=95 --ai "Simplifica la silueta" -o out/galleta.3mf --json
  cortador3d-cli generate --ai "Un gato sentado con ojos sencillos para el sello" -p stamp -o out/gato.stl --json
  cortador3d-cli generate --svg out/gato.svg --ai "Añade bigotes y acorta la cola" -o out/gato_v2.stl --json
  cortador3d-cli generate -i samples/estrella.png --svg out/estrella.svg -o out/estrella.stl --json
""");
            return;
        }
        if (cmd == "inspect")
        {
            Console.WriteLine("""
Uso: cortador3d-cli inspect --input <archivo> [opciones]

La IA diseña la geometría SVG a partir de la fuente, la app la convierte, construye
la malla y devuelve estadísticas y diagnósticos sin escribir archivos. Acepta las
mismas opciones de configuración que generate (--config, --preset, --set, --ai,
--svg, --json), sin --output/--format.
""");
            return;
        }
        if (cmd == "ai")
        {
            Console.WriteLine("""
Uso: cortador3d-cli ai "<instrucción>" [opciones]

Pide al asistente IA un parche de parámetros (sin generar malla) y devuelve el
texto, el parche propuesto y la configuración resultante. Acepta --config,
--preset, --set, --input (para contexto), --project-out y las opciones --ai-*.

Ejemplo:
  cortador3d-cli ai "Activa el sello y añade un asa puente" --json
""");
            return;
        }
        if (cmd is "ai-models" or "models")
        {
            Console.WriteLine($"""
Uso: cortador3d-cli ai-models [--vision-only] [--ai-cli <ruta>] [--json]

Lista los modelos de chat que ofrece la instalación local de OpenCode, con sus
variantes y si admiten imágenes. El modelo recomendado para diseñar cortadores
es {AiService.DefaultGeometryModel}; puedes usarlo con --ai-model <clave>.

Ejemplo:
  cortador3d-cli ai-models --vision-only --json
""");
            return;
        }
        Console.WriteLine($"""
Cortador3D Studio CLI {Version} — diseño de geometría con IA y generación local de cortadores

Uso:
  cortador3d-cli <comando> [opciones]

Comandos:
  generate (build, make)   Genera y exporta un cortador (STL/3MF/OBJ).
  inspect  (analyze)       Analiza la fuente y devuelve forma, malla y diagnósticos sin exportar.
  ai                       Pide a la IA un parche de parámetros en lenguaje natural.
  ai-models (models)       Lista los modelos ofrecidos por OpenCode (con visión y variantes).
  options  (params)        Lista parámetros, tipos, valores por defecto y rangos en JSON.
  presets  (preset)        Lista plantillas rápidas disponibles.
  version                  Muestra la versión.

Opciones globales:
  --json                   Salida JSON estructurada (recomendada para agentes).
  -h, --help               Muestra esta ayuda o la de un comando.
  -V, --version            Muestra la versión.

Flujo típico para un agente:
  1. cortador3d-cli options --json                       (descubrir parámetros)
  2. cortador3d-cli inspect -i imagen.png --json         (comprobar forma/malla)
  3. cortador3d-cli generate -i imagen.png -o salida.stl --set TargetWidthMm=80 --json
  4. Desde texto: cortador3d-cli generate --ai "una estrella con sello" -p stamp -o salida.stl --json
  5. Modificar SVG: cortador3d-cli generate --svg base.svg --ai "añade una sonrisa" -o nuevo.stl --json

La geometría 2D la diseña la IA conectada (OpenCode local) en SVG; la app convierte
ese SVG a malla 3D y exporta el resultado. «inspect» sigue necesitando una fuente.
""");
    }
}
