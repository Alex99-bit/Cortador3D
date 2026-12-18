using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Tests;

internal static partial class Program
{
    private static int _failed, _passed;
    private static readonly string OutDir = Path.Combine(Path.GetTempPath(), "cortador3d-tests");
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--generate-samples")
        {
            SampleGenerator.GenerateAll(args[1]);
            Console.WriteLine("Muestras generadas en " + Path.GetFullPath(args[1]));
            return 0;
        }
        Directory.CreateDirectory(OutDir);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Run("Perfil: estilos de filo y rebordes", TestProfiles);
        Run("Barrido circular con reborde superior", TestCircleDefault);
        Run("Barrido: reborde inferior, sin reborde", TestFlangeOptions);
        Run("Estrella con asa puente", TestStarHandle);
        Run("Donut (hueco) con sello y relieve", TestDonutStamp);
        Run("Sello: líneas de relieve dentro de la placa", TestStampDetails);
        Run("Imagen sintética: silueta + detalles", TestImagePipeline);
        Run("Muestras incluidas: clásico, sello, asa y Sobel", TestSampleAssets);
        Run("Sello automático (line art, icono relleno, ilustración)", TestAutoStampModes);
        Run("Fondo automático (transparencia y fondo de color)", TestAutoBackground);
        Run("Contorno: suavidad, esquinas y presupuesto de vértices", TestContourQuality);
        Run("Geometría IA: SVG a cortador (silueta, huecos y relieve)", TestAiSvgGeometry);
        Run("Sello: exportación boca abajo sin soportes", TestFlipStampExport);
        Run("Modelo: proyección STL/OBJ/GLB", TestModelPipeline);
        Run("Exportación STL/OBJ/3MF", TestExports);
        Run("Proyecto: guardar y cargar", TestProjectRoundtrip);
        Run("Casos límite y errores controlados", TestEdgeCases);
        Console.WriteLine();
        Console.WriteLine($"RESULTADO: {_passed} correctas, {_failed} fallidas");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            test();
            sw.Stop();
            _passed++;
            Console.WriteLine($"  OK   {name} ({sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _failed++;
            Console.WriteLine($"  FAIL {name} ({sw.ElapsedMilliseconds} ms): {ex.Message}");
            Console.WriteLine(ex.StackTrace);
        }
    }

    private static void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }

    private static Loop2 Circle(double r, int n = 64, double cx = 0, double cy = 0, bool hole = false)
    {
        var pts = new List<V2>();
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            pts.Add(new V2(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        var l = new Loop2 { Points = pts, IsHole = hole };
        l.Recalculate();
        return l;
    }

    private static Loop2 Star(double outer, double inner, int points = 5)
    {
        var pts = new List<V2>();
        for (int i = 0; i < points * 2; i++)
        {
            double a = Math.PI / 2 + i * Math.PI / points;
            double r = i % 2 == 0 ? outer : inner;
            pts.Add(new V2(r * Math.Cos(a), r * Math.Sin(a)));
        }
        var l = new Loop2 { Points = pts };
        l.Recalculate(); l.EnsureCcw();
        return l;
    }

    private static ShapeData ShapeFromLoops(params Loop2[] loops)
    {
        foreach (var l in loops) l.Recalculate();
        double minX = loops.Min(l => l.Min.X), maxX = loops.Max(l => l.Max.X), minY = loops.Min(l => l.Min.Y), maxY = loops.Max(l => l.Max.Y);
        return new ShapeData { Loops = loops.ToList(), WidthMm = maxX - minX, HeightMm = maxY - minY, SourceDescription = "test" };
    }

    private static void AssertValid(BuildResult r, string label)
    {
        var v = r.Validation;
        Assert(v.IsValid, $"{label}: malla no válida -> {string.Join("; ", v.Errors)} (tris={r.Mesh.Triangles.Count}, vol={v.VolumeCm3:0.###})");
        Assert(v.VolumeCm3 > 0.05, $"{label}: volumen demasiado bajo ({v.VolumeCm3})");
        Assert(r.Mesh.Triangles.Count > 20, $"{label}: muy pocos triángulos");
        Assert(r.Stats.Watertight, $"{label}: stats no marca watertight");
    }
}
