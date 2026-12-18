using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Cortador3D.Models;

namespace Cortador3D.Services;

public static class Exporters
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// Rigid 180° rotation around the X axis (x, y, z) → (x, -y, -z) plus translation so the object still rests
    /// on z = 0. For stamp cutters this puts the top rim on the bed, the plate bridges from the walls and the
    /// relief ridges grow upwards from the plate: no supports are needed. The printed cutter is flipped over
    /// for use. Winding is preserved because this is a proper rotation (not a mirror), so the embossed artwork
    /// is not mirrored.
    /// </summary>
    public static MeshData ForUpsideDownPrint(MeshData mesh)
    {
        var result = new MeshData();
        if (mesh.Vertices.Count == 0) return result;
        var (min, max) = mesh.Bounds();
        double sumY = min.Y + max.Y;
        foreach (var v in mesh.Vertices)
            result.Vertices.Add(new V3(v.X, sumY - v.Y, max.Z - v.Z));
        foreach (var t in mesh.Triangles)
            result.Triangles.Add(new Triangle3 { A = t.A, B = t.B, C = t.C, Region = t.Region });
        return result;
    }

    /// <summary>Stamp cutters with relief ridges are rotated upside-down on export so the ridges print upwards
    /// from the plate (support-free). Cutters with a handle keep the normal orientation because the handle
    /// would end up on the build plate.</summary>
    public static bool ShouldFlipStampForExport(CutterConfig cfg, MeshData mesh) =>
        cfg.StampEnabled && cfg.StampExportUpsideDown && cfg.HandleType == HandleType.None &&
        mesh.Triangles.Any(t => t.Region == RegionKind.Detail);

    /// <summary>Dispatches by format name: "stl", "3mf" (default fallback "obj").</summary>
    public static void Export(string path, string format, MeshData mesh, string? title = null)
    {
        switch (format.Trim().ToLowerInvariant())
        {
            case "stl": ExportStl(path, mesh); break;
            case "3mf": Export3Mf(path, mesh, title ?? Path.GetFileNameWithoutExtension(path)); break;
            default: ExportObj(path, mesh); break;
        }
    }

    public static void ExportStl(string path, MeshData mesh)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: false);
        var header = new byte[80];
        var title = Encoding.ASCII.GetBytes("Cortador3D Studio | cookie cutter | units: mm");
        Array.Copy(title, header, Math.Min(title.Length, 80));
        bw.Write(header);
        bw.Write((uint)mesh.Triangles.Count);
        foreach (var t in mesh.Triangles)
        {
            var a = mesh.Vertices[t.A]; var b = mesh.Vertices[t.B]; var c = mesh.Vertices[t.C];
            var n = V3.Cross(b - a, c - a).Normalized();
            bw.Write((float)n.X); bw.Write((float)n.Y); bw.Write((float)n.Z);
            foreach (var v in new[] { a, b, c })
            {
                bw.Write((float)v.X); bw.Write((float)v.Y); bw.Write((float)v.Z);
            }
            bw.Write((ushort)0);
        }
    }

    public static void ExportObj(string path, MeshData mesh)
    {
        var sb = new StringBuilder(mesh.Vertices.Count * 40 + mesh.Triangles.Count * 28);
        sb.AppendLine("# Cortador3D Studio - unidades: milímetros");
        foreach (var v in mesh.Vertices)
            sb.Append("v ").Append(v.X.ToString("0.####", Inv)).Append(' ').Append(v.Y.ToString("0.####", Inv)).Append(' ').Append(v.Z.ToString("0.####", Inv)).AppendLine();
        sb.AppendLine("o Cortador");
        foreach (var t in mesh.Triangles)
            sb.Append("f ").Append(t.A + 1).Append(' ').Append(t.B + 1).Append(' ').Append(t.C + 1).AppendLine();
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    public static void Export3Mf(string path, MeshData mesh, string? title = null)
    {
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/>" +
            "</Types>");
        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/>" +
            "</Relationships>");

        var sb = new StringBuilder(mesh.Vertices.Count * 72 + mesh.Triangles.Count * 44);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<model unit=\"millimeter\" xml:lang=\"es-ES\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">");
        sb.Append("<metadata name=\"Title\">").Append(System.Security.SecurityElement.Escape(title ?? "Cortador de galletas")).Append("</metadata>");
        sb.Append("<metadata name=\"Application\">Cortador3D Studio 1.1.0</metadata>");
        sb.Append("<metadata name=\"CreationDate\">").Append(DateTime.UtcNow.ToString("yyyy-MM-dd", Inv)).Append("</metadata>");
        sb.Append("<resources><object id=\"1\" type=\"model\" name=\"Cortador\"><mesh><vertices>");
        foreach (var v in mesh.Vertices)
            sb.Append("<vertex x=\"").Append(v.X.ToString("0.###", Inv)).Append("\" y=\"").Append(v.Y.ToString("0.###", Inv))
              .Append("\" z=\"").Append(v.Z.ToString("0.###", Inv)).Append("\"/>");
        sb.Append("</vertices><triangles>");
        foreach (var t in mesh.Triangles)
            sb.Append("<triangle v1=\"").Append(t.A).Append("\" v2=\"").Append(t.B).Append("\" v3=\"").Append(t.C).Append("\"/>");
        sb.Append("</triangles></mesh></object></resources><build><item objectid=\"1\"/></build></model>");
        WriteEntry(zip, "3D/3dmodel.model", sb.ToString());
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
