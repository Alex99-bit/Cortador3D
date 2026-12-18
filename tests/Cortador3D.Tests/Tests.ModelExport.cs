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
    private static void TestModelPipeline()
    {
        // UV sphere as STL source
        var mesh = new TriMesh { FormatName = "test" };
        int rings = 28, segs = 56;
        mesh.Vertices.Add(new V3(0, 0, 30));
        for (int r = 1; r < rings; r++)
        {
            double phi = Math.PI * r / rings;
            for (int s = 0; s < segs; s++)
            {
                double th = 2 * Math.PI * s / segs;
                mesh.Vertices.Add(new V3(25 * Math.Sin(phi) * Math.Cos(th), 25 * Math.Sin(phi) * Math.Sin(th), 30 * Math.Cos(phi)));
            }
        }
        mesh.Vertices.Add(new V3(0, 0, -30));
        int south = mesh.Vertices.Count - 1;
        int Idx(int r, int s) => 1 + (r - 1) * segs + ((s % segs + segs) % segs);
        for (int s = 0; s < segs; s++) mesh.Triangles.Add((0, Idx(1, s), Idx(1, s + 1)));
        for (int r = 1; r < rings - 1; r++)
            for (int s = 0; s < segs; s++)
            {
                int a = Idx(r, s), b = Idx(r, s + 1), c = Idx(r + 1, s), d = Idx(r + 1, s + 1);
                mesh.Triangles.Add((a, c, b)); mesh.Triangles.Add((b, c, d));
            }
        for (int s = 0; s < segs; s++) mesh.Triangles.Add((south, Idx(rings - 1, s + 1), Idx(rings - 1, s)));

        // Temporary mesh -> binary STL to exercise the real importer
        var tmp = new MeshData();
        foreach (var v in mesh.Vertices) tmp.AddVertex(v);
        foreach (var t in mesh.Triangles) tmp.AddTriangle(t.A, t.B, t.C, RegionKind.Body);
        string stlPath = Path.Combine(OutDir, "sphere_source.stl");
        Exporters.ExportStl(stlPath, tmp);
        var loaded = ModelShapeExtractor.LoadStl(stlPath);
        Assert(loaded.Triangles.Count == mesh.Triangles.Count, $"STL: triángulos esperados {mesh.Triangles.Count}, leídos {loaded.Triangles.Count}");

        var cfg = new CutterConfig { ProjectionAxis = ProjectionAxis.Z, ModelResolution = 320, TargetWidthMm = 75, StampEnabled = false, SmoothingLevel = 2 };
        var shape = ModelShapeExtractor.ExtractFromFile(stlPath, cfg);
        Assert(shape.Loops.Count >= 1, "modelo: sin contornos");
        Assert(Math.Abs(shape.WidthMm - 75) < 0.2, $"modelo ancho esperado 75, real {shape.WidthMm:0.00}");
        Assert(Math.Abs(shape.HeightMm - 75) < 1.5, $"esfera proyectada debería ser casi circular, alto {shape.HeightMm:0.00}");
        var cutter = CutterBuilder.Build(shape, cfg);
        AssertValid(cutter, "cutter de esfera STL");
        Exporters.ExportStl(Path.Combine(OutDir, "sphere_cutter.stl"), cutter.Mesh);

        // OBJ with simple quad
        string objPath = Path.Combine(OutDir, "diamond.obj");
        File.WriteAllText(objPath, "v 0 25 0\nv 25 0 0\nv 0 -25 0\nv -25 0 0\nf 1 2 3 4\n");
        var objShape = ModelShapeExtractor.ExtractFromFile(objPath, new CutterConfig { TargetWidthMm = 60, ModelResolution = 256, StampEnabled = false, SmoothingLevel = 1 });
        Assert(objShape.Loops.Count == 1, "OBJ: contornos");
        var rObj = CutterBuilder.Build(objShape, new CutterConfig { TargetWidthMm = 60, StampEnabled = false });
        AssertValid(rObj, "cutter OBJ rombo");

        // Minimal GLB: a single triangle (projection area should exist)
        string glbPath = Path.Combine(OutDir, "tri.glb");
        WriteMinimalGlb(glbPath);
        var glbMesh = ModelShapeExtractor.LoadGlb(glbPath);
        Assert(glbMesh.Triangles.Count == 2, $"GLB: se esperaban 2 triángulos, hay {glbMesh.Triangles.Count}");
        Console.WriteLine("       STL, OBJ y GLB importados y convertidos correctamente");
    }

    private static void WriteMinimalGlb(string path)
    {
        // A unit square made of two triangles, positions float32, indices uint16.
        byte[] bin = new byte[4 * 4 * 3 + 6 * 2]; // positions (4 vec3) + 6 uint16 indices
        float[] pos = { 0, 0, 0, 20, 0, 0, 20, 20, 0, 0, 20, 0 };
        for (int i = 0; i < 12; i++) BitConverter.GetBytes(pos[i]).CopyTo(bin, i * 4);
        ushort[] idx = { 0, 1, 2, 0, 2, 3 };
        for (int i = 0; i < 6; i++) BitConverter.GetBytes(idx[i]).CopyTo(bin, 48 + i * 2);
        string json = "{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],\"nodes\":[{\"mesh\":0}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}]," +
                      "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\",\"min\":[0,0,0],\"max\":[20,20,0]},{\"bufferView\":1,\"componentType\":5123,\"count\":6,\"type\":\"SCALAR\"}]," +
                      "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":48},{\"buffer\":0,\"byteOffset\":48,\"byteLength\":12}],\"buffers\":[{\"byteLength\":" + bin.Length + "}]}";
        var jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);
        int jsonPad = (4 - jsonBytes.Length % 4) % 4;
        int binPad = (4 - bin.Length % 4) % 4;
        int total = 12 + 8 + jsonBytes.Length + jsonPad + 8 + bin.Length + binPad;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(0x46546C67); bw.Write(2); bw.Write(total);
        bw.Write(jsonBytes.Length + jsonPad); bw.Write(0x4E4F534A); bw.Write(jsonBytes); for (int i = 0; i < jsonPad; i++) bw.Write((byte)0x20);
        bw.Write(bin.Length + binPad); bw.Write(0x004E4942); bw.Write(bin); for (int i = 0; i < binPad; i++) bw.Write((byte)0);
    }

    private static void TestExports()
    {
        var r = CutterBuilder.Build(ShapeFromLoops(Circle(35)), new CutterConfig { StampEnabled = true, DetailMode = DetailMode.None });
        string stl = Path.Combine(OutDir, "export.stl");
        Exporters.ExportStl(stl, r.Mesh);
        long expected = 84 + 50L * r.Mesh.Triangles.Count;
        Assert(new FileInfo(stl).Length == expected, $"STL tamaño esperado {expected}, real {new FileInfo(stl).Length}");
        var loaded = ModelShapeExtractor.LoadStl(stl);
        Assert(loaded.Triangles.Count == r.Mesh.Triangles.Count, "STL ida y vuelta: triángulos");
        string obj = Path.Combine(OutDir, "export.obj");
        Exporters.ExportObj(obj, r.Mesh);
        Assert(File.ReadAllText(obj).Contains("\nf "), "OBJ sin caras");
        string mf = Path.Combine(OutDir, "export.3mf");
        Exporters.Export3Mf(mf, r.Mesh, "Círculo <prueba> & sello");
        using (var zip = ZipFile.OpenRead(mf))
        {
            Assert(zip.GetEntry("[Content_Types].xml") != null, "3MF sin Content_Types");
            Assert(zip.GetEntry("_rels/.rels") != null, "3MF sin rels");
            var model = zip.GetEntry("3D/3dmodel.model");
            Assert(model != null, "3MF sin modelo");
            using var sr = new StreamReader(model!.Open());
            var xml = sr.ReadToEnd();
            Assert(xml.Contains("unit=\"millimeter\""), "3MF unidad");
            Assert(xml.Contains("Círculo &lt;prueba&gt; &amp; sello"), "3MF título escapado");
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var ns = doc.Root!.Name.Namespace;
            Assert(doc.Descendants(ns + "triangle").Count() == r.Mesh.Triangles.Count, "3MF número de triángulos");
            Assert(doc.Descendants(ns + "vertex").Count() == r.Mesh.Vertices.Count, "3MF número de vértices");
        }
        Console.WriteLine($"       STL {new FileInfo(stl).Length / 1024.0:0} KB, 3MF {new FileInfo(mf).Length / 1024.0:0} KB");
    }

    private static void TestProjectRoundtrip()
    {
        var cfg = new CutterConfig { TargetWidthMm = 93.5, CutHeightMm = 21, EdgeStyle = EdgeStyle.OuterBevel, StampEnabled = true, StampExportUpsideDown = false, DetailMode = DetailMode.EdgesSobel, HandleType = HandleType.Bridge, HandleAngleDeg = 35, BackgroundMode = BackgroundMode.Alpha };
        const string projectSvg = "<svg><g id=\"silhouette\"><circle cx=\"50\" cy=\"50\" r=\"40\"/></g></svg>";
        var project = new ProjectFile
        {
            SourceType = "image", SourcePath = @"C:\ruta\galleta.png", Config = cfg,
            GeometrySvg = projectSvg, GeometrySummary = "Geometría de prueba"
        };
        string path = Path.Combine(OutDir, "proyecto.cortador3d");
        ProjectStore.Save(path, project);
        var loaded = ProjectStore.Load(path);
        Assert(loaded.SourceType == "image" && loaded.SourcePath == project.SourcePath, "metadatos del proyecto");
        Assert(loaded.GeometrySvg == projectSvg && loaded.GeometrySummary == project.GeometrySummary,
            "el SVG editable debe conservarse en el proyecto");
        Assert(loaded.Config.TargetWidthMm == 93.5 && loaded.Config.EdgeStyle == EdgeStyle.OuterBevel && loaded.Config.DetailMode == DetailMode.EdgesSobel && loaded.Config.HandleType == HandleType.Bridge && loaded.Config.HandleAngleDeg == 35 && loaded.Config.BackgroundMode == BackgroundMode.Alpha && !loaded.Config.StampExportUpsideDown, "configuración del proyecto no coincide");
    }

    private static void TestEdgeCases()
    {
        // Empty shape should fail cleanly.
        bool threw = false;
        try { CutterBuilder.Build(new ShapeData(), new CutterConfig()); } catch (CutterBuildException) { threw = true; }
        Assert(threw, "shape vacío debe lanzar CutterBuildException");

        // Huge wall thickness on a small star should be detected (rail self-intersection) or produce a valid mesh, never an invalid one.
        var thinStar = ShapeFromLoops(Star(40, 8, 5));
        var cfg = new CutterConfig { WallThicknessMm = 4.0, FlangeEnabled = true, FlangeWidthMm = 8.0, StampEnabled = false };
        try
        {
            var r = CutterBuilder.Build(thinStar, cfg);
            AssertValid(r, "estrella fina parámetros extremos");
        }
        catch (CutterBuildException ex)
        {
            Assert(ex.Message.Length > 20, "error explicativo");
            Console.WriteLine($"       rechazo controlado: {ex.Message[..Math.Min(70, ex.Message.Length)]}...");
        }

        // AI patch partial application
        var c = new CutterConfig();
        var patch = new Dictionary<string, object?> { ["wallheightmm"] = 25.0, ["EdgeStyle"] = "OuterBevel", ["FlangeEnabled"] = "false", ["StampEnabled"] = true, ["UnknownKey"] = 123, ["HandleType"] = "Bridge" };
        var applied = c.ApplyPartial(patch);
        Assert(applied.Count == 5, $"se esperaban 5 cambios aplicados, hubo {applied.Count}: {string.Join(",", applied)}");
        Assert(c.CutHeightMm == 25 && c.EdgeStyle == EdgeStyle.OuterBevel && !c.FlangeEnabled && c.StampEnabled && c.HandleType == HandleType.Bridge, "parche IA no aplicado correctamente");

        // Empty image / no foreground -> descriptive error
        var empty = new BitmapData { Width = 64, Height = 64, Bgra = new byte[64 * 64 * 4] };
        for (int i = 0; i < 64 * 64; i++) { empty.Bgra[i * 4] = 255; empty.Bgra[i * 4 + 1] = 255; empty.Bgra[i * 4 + 2] = 255; empty.Bgra[i * 4 + 3] = 255; }
        threw = false;
        try { ImageShapeExtractor.Extract(empty, new CutterConfig()); } catch (ShapeExtractionException ex) { threw = ex.Message.Contains("forma"); }
        Assert(threw, "imagen vacía debe lanzar error explicativo");
    }
}
