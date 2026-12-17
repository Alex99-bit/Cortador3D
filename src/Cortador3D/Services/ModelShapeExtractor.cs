using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class TriMesh
{
    public List<V3> Vertices { get; } = new();
    public List<(int A, int B, int C)> Triangles { get; } = new();
    public string FormatName { get; set; } = "";
}

public static class ModelShapeExtractor
{
    public static readonly string[] SupportedExtensions = { ".stl", ".obj", ".glb" };

    public static ShapeData ExtractFromFile(string path, CutterConfig cfg)
    {
        var mesh = LoadMesh(path);
        if (mesh.Triangles.Count == 0) throw new ShapeExtractionException("El modelo 3D no contiene triángulos.");
        var (mask, res, desc) = RasterizeProjection(mesh, cfg);
        int fg = 0; foreach (bool b in mask) if (b) fg++;
        if (fg < 20) throw new ShapeExtractionException("La proyección del modelo está vacía. Prueba con otro eje de proyección o revisa la escala del modelo.");
        var shape = ImageShapeExtractor.VectorizeMask(mask, null!, null!, res, res, cfg, desc, "proyección del modelo");
        shape.Diagnostics.Insert(0, $"Modelo {mesh.FormatName}: {mesh.Triangles.Count:N0} triángulos, {mesh.Vertices.Count:N0} vértices. Proyección {cfg.ProjectionAxis.ToDisplay()} a {res}×{res} px.");
        return shape;
    }

    public static TriMesh LoadMesh(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".stl" => LoadStl(path),
            ".obj" => LoadObj(path),
            ".glb" => LoadGlb(path),
            _ => throw new ShapeExtractionException($"Formato «{ext}» no compatible. Usa STL, OBJ o GLB.")
        };
    }

    // ------------------------------------------------------------------ STL
    public static TriMesh LoadStl(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 15) throw new ShapeExtractionException("El archivo STL está vacío o dañado.");
        bool binary = false;
        int triCount = 0;
        if (data.Length >= 84)
        {
            triCount = (int)BitConverter.ToUInt32(data, 80);
            long expected = 84L + 50L * triCount;
            if (triCount > 0 && expected == data.Length) binary = true;
            else if (triCount > 0 && expected < data.Length && !StartsWithSolid(data)) binary = true;
        }
        var mesh = new TriMesh { FormatName = "STL" };
        if (binary)
        {
            long maxTris = Math.Min(triCount, (data.Length - 84) / 50);
            for (int i = 0; i < maxTris; i++)
            {
                int o = 84 + i * 50 + 12;
                int baseIdx = mesh.Vertices.Count;
                for (int k = 0; k < 3; k++)
                {
                    float x = BitConverter.ToSingle(data, o + k * 12);
                    float y = BitConverter.ToSingle(data, o + k * 12 + 4);
                    float z = BitConverter.ToSingle(data, o + k * 12 + 8);
                    if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) { x = y = z = 0; }
                    mesh.Vertices.Add(new V3(x, y, z));
                }
                if ((mesh.Vertices[baseIdx + 1] - mesh.Vertices[baseIdx]).LengthSq > 0 &&
                    (mesh.Vertices[baseIdx + 2] - mesh.Vertices[baseIdx]).LengthSq > 0)
                    mesh.Triangles.Add((baseIdx, baseIdx + 1, baseIdx + 2));
            }
            return mesh;
        }
        // ASCII STL
        string text = Encoding.UTF8.GetString(data);
        var current = new List<V3>(3);
        using var sr = new StringReader(text);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) continue;
            if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
            {
                current.Add(new V3(x, y, z));
                if (current.Count == 3)
                {
                    int b = mesh.Vertices.Count;
                    mesh.Vertices.AddRange(current);
                    mesh.Triangles.Add((b, b + 1, b + 2));
                    current.Clear();
                }
            }
        }
        if (mesh.Triangles.Count == 0) throw new ShapeExtractionException("No se encontraron triángulos en el archivo STL.");
        return mesh;
    }

    private static bool StartsWithSolid(byte[] data)
    {
        int n = Math.Min(5, data.Length);
        return Encoding.ASCII.GetString(data, 0, n).Equals("solid", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ OBJ
    public static TriMesh LoadObj(string path)
    {
        var mesh = new TriMesh { FormatName = "OBJ" };
        var verts = new List<V3>();
        using var sr = new StreamReader(path, Encoding.UTF8);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 &&
                    double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                    double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                {
                    mesh.Vertices.Add(new V3(x, y, z));
                    verts.Add(new V3(x, y, z));
                }
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var idx = new List<int>(p.Length - 1);
                for (int i = 1; i < p.Length; i++)
                {
                    string token = p[i];
                    int slash = token.IndexOf('/');
                    if (slash >= 0) token = token[..slash];
                    if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int vi)) continue;
                    if (vi < 0) vi = verts.Count + vi; else vi -= 1;
                    if (vi >= 0 && vi < verts.Count) idx.Add(vi);
                }
                for (int i = 1; i + 1 < idx.Count; i++)
                    mesh.Triangles.Add((idx[0], idx[i], idx[i + 1]));
            }
        }
        if (mesh.Triangles.Count == 0) throw new ShapeExtractionException("No se encontraron caras en el archivo OBJ.");
        return mesh;
    }

    // ------------------------------------------------------------------ GLB (glTF 2.0 binary)
    public static TriMesh LoadGlb(string path)
    {
        var mesh = new TriMesh { FormatName = "GLB" };
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != 0x46546C67)
            throw new ShapeExtractionException("El archivo GLB no es válido.");
        int offset = 12;
        string? json = null; byte[]? bin = null;
        while (offset + 8 <= data.Length)
        {
            int chunkLen = (int)BitConverter.ToUInt32(data, offset);
            int chunkType = (int)BitConverter.ToUInt32(data, offset + 4);
            int start = offset + 8;
            if (start + chunkLen > data.Length) break;
            if (chunkType == 0x4E4F534A) json = Encoding.UTF8.GetString(data, start, chunkLen).TrimEnd('\0', ' ');
            else if (chunkType == 0x004E4942) { bin = new byte[chunkLen]; Array.Copy(data, start, bin, 0, chunkLen); }
            offset = start + chunkLen + ((4 - (chunkLen % 4)) % 4);
        }
        if (json == null || bin == null) throw new ShapeExtractionException("GLB sin bloque JSON o binario.");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("meshes", out var meshes) || !root.TryGetProperty("accessors", out var accessors) ||
            !root.TryGetProperty("bufferViews", out var bufferViews))
            throw new ShapeExtractionException("El GLB no contiene mallas incrustadas.");

        float[] ReadFloats(int accessorIndex, int components)
        {
            var acc = accessors[accessorIndex];
            if (!acc.TryGetProperty("bufferView", out var bvProp)) return Array.Empty<float>();
            var bv = bufferViews[bvProp.GetInt32()];
            int count = acc.GetProperty("count").GetInt32();
            int accOffset = acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
            int bvOffset = bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0;
            int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : components * 4;
            int start = bvOffset + accOffset;
            var res = new float[count * components];
            for (int i = 0; i < count; i++)
                for (int c = 0; c < components; c++)
                {
                    int pos = start + i * stride + c * 4;
                    if (pos >= 0 && pos + 4 <= bin.Length) res[i * components + c] = BitConverter.ToSingle(bin, pos);
                }
            return res;
        }

        int[] ReadIndices(int accessorIndex)
        {
            var acc = accessors[accessorIndex];
            if (!acc.TryGetProperty("bufferView", out var bvProp)) return Array.Empty<int>();
            var bv = bufferViews[bvProp.GetInt32()];
            int count = acc.GetProperty("count").GetInt32();
            int compType = acc.GetProperty("componentType").GetInt32();
            int accOffset = acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
            int bvOffset = bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0;
            int start = bvOffset + accOffset;
            int elem = compType == 5121 ? 1 : compType == 5123 ? 2 : 4;
            var res = new int[count];
            for (int i = 0; i < count; i++)
            {
                int pos = start + i * elem;
                if (pos < 0 || pos + elem > bin.Length) continue;
                res[i] = compType == 5121 ? bin[pos] : compType == 5123 ? BitConverter.ToUInt16(bin, pos) : (int)BitConverter.ToUInt32(bin, pos);
            }
            return res;
        }

        Matrix4x4? ReadNodeMatrix(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out var m) && m.GetArrayLength() == 16)
            {
                var a = new float[16]; for (int i = 0; i < 16; i++) a[i] = m[i].GetSingle();
                // glTF stores column-major matrices; System.Numerics uses row-vector convention.
                return new Matrix4x4(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);
            }
            Vector3 t = Vector3.Zero, s = Vector3.One;
            Quaternion q = Quaternion.Identity;
            if (node.TryGetProperty("translation", out var tp) && tp.GetArrayLength() == 3)
                t = new Vector3(tp[0].GetSingle(), tp[1].GetSingle(), tp[2].GetSingle());
            if (node.TryGetProperty("rotation", out var rp) && rp.GetArrayLength() == 4)
                q = Quaternion.Normalize(new Quaternion(rp[0].GetSingle(), rp[1].GetSingle(), rp[2].GetSingle(), rp[3].GetSingle()));
            if (node.TryGetProperty("scale", out var sp) && sp.GetArrayLength() == 3)
                s = new Vector3(sp[0].GetSingle(), sp[1].GetSingle(), sp[2].GetSingle());
            if (!node.TryGetProperty("matrix", out _) && !node.TryGetProperty("translation", out _) &&
                !node.TryGetProperty("rotation", out _) && !node.TryGetProperty("scale", out _)) return null;
            return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
        }

        void ProcessNode(int nodeIndex, Matrix4x4 parent, int depth)
        {
            if (depth > 64 || nodeIndex < 0 || nodeIndex >= root.GetProperty("nodes").GetArrayLength()) return;
            var node = root.GetProperty("nodes")[nodeIndex];
            var local = ReadNodeMatrix(node) ?? Matrix4x4.Identity;
            var world = local * parent;
            if (node.TryGetProperty("mesh", out var meshProp))
            {
                var m = meshes[meshProp.GetInt32()];
                if (m.TryGetProperty("primitives", out var prims))
                {
                    foreach (var prim in prims.EnumerateArray())
                    {
                        if (prim.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) continue;
                        if (!prim.TryGetProperty("attributes", out var attrs) || !attrs.TryGetProperty("POSITION", out var posProp)) continue;
                        var pos = ReadFloats(posProp.GetInt32(), 3);
                        int vcount = pos.Length / 3;
                        if (vcount == 0) continue;
                        int baseIdx = mesh.Vertices.Count;
                        for (int i = 0; i < vcount; i++)
                        {
                            var v = Vector3.Transform(new Vector3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]), world);
                            mesh.Vertices.Add(new V3(v.X, v.Y, v.Z));
                        }
                        int[] ind = prim.TryGetProperty("indices", out var ip) ? ReadIndices(ip.GetInt32()) : Enumerable.Range(0, vcount).ToArray();
                        for (int i = 0; i + 2 < ind.Length; i += 3)
                        {
                            if (ind[i] < vcount && ind[i + 1] < vcount && ind[i + 2] < vcount)
                                mesh.Triangles.Add((baseIdx + ind[i], baseIdx + ind[i + 1], baseIdx + ind[i + 2]));
                        }
                    }
                }
            }
            if (node.TryGetProperty("children", out var children))
                foreach (var ch in children.EnumerateArray()) ProcessNode(ch.GetInt32(), world, depth + 1);
        }

        if (root.TryGetProperty("scenes", out var scenes) && scenes.GetArrayLength() > 0)
        {
            int sceneIdx = root.TryGetProperty("scene", out var sc) ? sc.GetInt32() : 0;
            if (sceneIdx >= scenes.GetArrayLength()) sceneIdx = 0;
            if (scenes[sceneIdx].TryGetProperty("nodes", out var nodes))
                foreach (var n in nodes.EnumerateArray()) ProcessNode(n.GetInt32(), Matrix4x4.Identity, 0);
        }
        else if (root.TryGetProperty("nodes", out var allNodes))
        {
            for (int i = 0; i < allNodes.GetArrayLength(); i++) ProcessNode(i, Matrix4x4.Identity, 0);
        }
        if (mesh.Triangles.Count == 0) throw new ShapeExtractionException("El GLB no contiene triángulos utilizables (puede usar compresión Draco).");
        return mesh;
    }

    // ------------------------------------------------------------------ projection + rasterisation
    public static (bool[] Mask, int Resolution, string Description) RasterizeProjection(TriMesh mesh, CutterConfig cfg)
    {
        int res = Math.Clamp((int)Math.Round(cfg.ModelResolution), 96, 1400);
        double ang = cfg.ModelRotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(ang), sin = Math.Sin(ang);
        int n = mesh.Vertices.Count;
        var px = new double[n];
        var py = new double[n];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < n; i++)
        {
            var v = mesh.Vertices[i];
            (double u, double w) = cfg.ProjectionAxis switch
            {
                ProjectionAxis.Z => (v.X, v.Y),
                ProjectionAxis.Y => (v.X, v.Z),
                _ => (v.Y, v.Z)
            };
            double ru = u * cos - w * sin;
            double rw = u * sin + w * cos;
            px[i] = ru; py[i] = rw;
            if (ru < minX) minX = ru; if (ru > maxX) maxX = ru;
            if (rw < minY) minY = rw; if (rw > maxY) maxY = rw;
        }
        double bw = maxX - minX, bh = maxY - minY;
        double maxDim = Math.Max(bw, bh);
        if (maxDim < 1e-12) throw new ShapeExtractionException("El modelo proyectado es degenerado (todas las vistas coinciden).");
        double pad = 8;
        double scale = (res - 2 * pad) / maxDim;
        double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
        var sx = new double[n]; var sy = new double[n];
        for (int i = 0; i < n; i++)
        {
            sx[i] = res * 0.5 + (px[i] - cx) * scale;
            sy[i] = res * 0.5 - (py[i] - cy) * scale;
        }
        var mask = new bool[res * res];
        foreach (var (a, b, c) in mesh.Triangles)
        {
            FillTriangle(mask, res, sx[a], sy[a], sx[b], sy[b], sx[c], sy[c]);
        }
        MaskOps.ClearBorder(mask, res, res, 2);
        int closeR = res >= 700 ? 1 : 2;
        // Close pinholes between rasterised triangles, then remove isolated specks.
        var closed = MaskOps.Erode(MaskOps.Dilate(mask, res, res, closeR), res, res, closeR);
        var opened = MaskOps.Dilate(MaskOps.Erode(closed, res, res, closeR), res, res, closeR);
        Array.Copy(opened, mask, mask.Length);
        MaskOps.ClearBorder(mask, res, res, 2);
        string desc = $"Modelo {mesh.FormatName} · {cfg.ProjectionAxis.ToDisplay()}";
        return (mask, res, desc);
    }

    private static void FillTriangle(bool[] mask, int res, double x0, double y0, double x1, double y1, double x2, double y2)
    {
        double minY = Math.Min(y0, Math.Min(y1, y2));
        double maxY = Math.Max(y0, Math.Max(y1, y2));
        if (maxY < 0 || minY >= res) return;
        int yStart = Math.Max(0, (int)Math.Floor(minY));
        int yEnd = Math.Min(res - 1, (int)Math.Ceiling(maxY));
        for (int y = yStart; y <= yEnd; y++)
        {
            double yc = y + 0.5;
            int count = 0;
            double xi0 = 0, xi1 = 0;
            EdgeHit(x0, y0, x1, y1, yc, ref xi0, ref xi1, ref count);
            EdgeHit(x1, y1, x2, y2, yc, ref xi0, ref xi1, ref count);
            EdgeHit(x2, y2, x0, y0, yc, ref xi0, ref xi1, ref count);
            if (count < 2) continue;
            double xl = Math.Min(xi0, xi1), xr = Math.Max(xi0, xi1);
            int startX = Math.Max(0, (int)Math.Ceiling(xl - 0.5));
            int endX = Math.Min(res - 1, (int)Math.Floor(xr - 0.5));
            if (endX < startX)
            {
                endX = Math.Min(res - 1, (int)Math.Floor(xr - 0.5));
                startX = endX;
                if (endX < 0 || startX >= res) continue;
            }
            int row = y * res;
            for (int x = startX; x <= endX; x++) mask[row + x] = true;
        }
    }

    private static void EdgeHit(double ax, double ay, double bx, double by, double yc, ref double xi0, ref double xi1, ref int count)
    {
        if (Math.Abs(by - ay) < 1e-12) return;
        // Half-open rule avoids double counting shared vertices.
        if ((ay <= yc && yc < by) || (by <= yc && yc < ay))
        {
            double t = (yc - ay) / (by - ay);
            double x = ax + (bx - ax) * t;
            if (count == 0) xi0 = x; else if (count == 1) xi1 = x;
            count++;
        }
    }
}
