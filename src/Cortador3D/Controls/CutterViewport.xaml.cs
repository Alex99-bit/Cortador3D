using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Cortador3D.Models;

namespace Cortador3D.Controls;

/// <summary>Interactive WPF 3D viewport: orbit with left drag, pan with right/middle drag, zoom with wheel, Z-up.</summary>
public partial class CutterViewport : UserControl
{
    private readonly DirectionalLight _keyLight = new() { Color = Color.FromRgb(0xFF, 0xF3, 0xE2) };
    private readonly DirectionalLight _fillLight = new() { Color = Color.FromRgb(0x70, 0x7E, 0x99) };
    private readonly DirectionalLight _rimLight = new() { Color = Color.FromRgb(0x94, 0x78, 0x52) };
    private readonly AmbientLight _ambient = new(Color.FromRgb(0x50, 0x50, 0x5A));

    private MeshData? _mesh;
    private double _yaw = -58, _pitch = 36, _distance = 300;
    private Point3D _target = new(0, 0, 10);
    private Point3D _defaultTarget = new(0, 0, 10);
    private double _defaultDistance = 300;
    private double _radius = 60;
    private bool _autoFrame = true;
    private bool _orbiting, _panning;
    private Point _lastMouse;
    private bool _showGrid = true;
    private Model3D? _gridModel;

    private static readonly Material BodyMaterial = MakeMaterial(Color.FromRgb(0xF2, 0x9E, 0x38), 0.55, 34, Color.FromArgb(0x50, 0xFF, 0xF1, 0xDC));
    private static readonly Material HandleMaterial = MakeMaterial(Color.FromRgb(0xFF, 0xC1, 0x5C), 0.55, 32, Color.FromArgb(0x48, 0xFF, 0xF1, 0xDC));
    private static readonly Material PlateMaterial = MakeMaterial(Color.FromRgb(0x50, 0x5B, 0x6C), 0.3, 22, Color.FromArgb(0x38, 0xCF, 0xDF, 0xFF));
    private static readonly Material DetailMaterial = MakeMaterial(Color.FromRgb(0xFB, 0xDF, 0xA6), 0.28, 24, Color.FromArgb(0x30, 0xFF, 0xF5, 0xE0));

    public CutterViewport()
    {
        InitializeComponent();
        var group = new Model3DGroup();
        group.Children.Add(_ambient);
        group.Children.Add(_keyLight);
        group.Children.Add(_fillLight);
        group.Children.Add(_rimLight);
        LightsVisual.Content = group;

        HitArea.MouseLeftButtonDown += HitArea_MouseLeftButtonDown;
        HitArea.MouseLeftButtonUp += HitArea_MouseLeftButtonUp;
        HitArea.MouseRightButtonDown += HitArea_MouseRightButtonDown;
        HitArea.MouseRightButtonUp += HitArea_MouseRightButtonUp;
        HitArea.MouseDown += HitArea_MouseDown;
        HitArea.MouseUp += HitArea_MouseUp;
        HitArea.MouseMove += HitArea_MouseMove;
        HitArea.MouseWheel += HitArea_MouseWheel;
        HitArea.LostMouseCapture += (_, _) => { _orbiting = _panning = false; };
        Loaded += (_, _) => { if (ModelVisual.Content == null) Fit(); };
        UpdateCamera();
    }

    public bool ShowGrid
    {
        get => _showGrid;
        set
        {
            _showGrid = value;
            GridVisual.Content = value && _pitch > -3 ? _gridModel : null;
        }
    }

    public bool HasModel => _mesh is { Triangles.Count: > 0 };

    public void SetMesh(MeshData? mesh, bool fitView)
    {
        _mesh = mesh;
        BuildModel();
        ComputeFrame();
        if (fitView) Fit();
        else
        {
            if (_autoFrame)
            {
                _target = _defaultTarget;
                _distance = _defaultDistance;
            }
            UpdateCamera();
        }
        _gridModel = BuildGrid();
        UpdateCamera();
    }

    public void Fit()
    {
        _yaw = -58; _pitch = 36;
        _target = _defaultTarget;
        _distance = _defaultDistance;
        _autoFrame = true;
        UpdateCamera();
    }

    /// <summary>Orbits below the cutting plane so the underside of the stamp (embossed reliefs) is clearly visible.</summary>
    public void ViewFromBelow()
    {
        // Almost straight up from below: the pattern on the plate is fully visible with only a hint of depth.
        _yaw = -58; _pitch = -68;
        _target = _defaultTarget;
        _distance = _defaultDistance * 0.92;
        _autoFrame = false;
        UpdateCamera();
    }

    public bool IsViewedFromBelow => _pitch < -3;

    private void ComputeFrame()
    {
        if (_mesh is null || _mesh.Triangles.Count == 0)
        {
            _radius = 60; _defaultTarget = new Point3D(0, 0, 10); _defaultDistance = 300;
            return;
        }
        var (min, max) = _mesh.Bounds();
        double w = max.X - min.X, d = max.Y - min.Y, h = max.Z - min.Z;
        double cx = (min.X + max.X) * 0.5, cy = (min.Y + max.Y) * 0.5;
        _radius = 0.5 * Math.Sqrt(w * w + d * d + h * h);
        _defaultTarget = new Point3D(cx, cy, min.Z + h * 0.42);
        double fov = Camera.FieldOfView * Math.PI / 180.0;
        _defaultDistance = Math.Max(45, _radius / Math.Sin(fov * 0.5) * 1.08);
    }

    private void BuildModel()
    {
        if (_mesh is null || _mesh.Triangles.Count == 0)
        {
            ModelVisual.Content = null;
            return;
        }
        var group = new Model3DGroup();
        foreach (var region in new[] { RegionKind.Body, RegionKind.Plate, RegionKind.Detail, RegionKind.Handle })
        {
            var tris = _mesh.Triangles.Where(t => t.Region == region).ToList();
            if (tris.Count == 0) continue;
            var positions = new Point3DCollection(tris.Count * 3);
            var normals = new Vector3DCollection(tris.Count * 3);
            var indices = new Int32Collection(tris.Count * 3);
            int vi = 0;
            foreach (var t in tris)
            {
                var a = _mesh.Vertices[t.A]; var b = _mesh.Vertices[t.B]; var c = _mesh.Vertices[t.C];
                var n = V3.Cross(b - a, c - a).Normalized();
                var nv = new Vector3D(n.X, n.Y, n.Z);
                positions.Add(new Point3D(a.X, a.Y, a.Z)); positions.Add(new Point3D(b.X, b.Y, b.Z)); positions.Add(new Point3D(c.X, c.Y, c.Z));
                normals.Add(nv); normals.Add(nv); normals.Add(nv);
                indices.Add(vi++); indices.Add(vi++); indices.Add(vi++);
            }
            var geom = new MeshGeometry3D { Positions = positions, Normals = normals, TriangleIndices = indices };
            geom.Freeze();
            var mat = region switch
            {
                RegionKind.Plate => PlateMaterial,
                RegionKind.Detail => DetailMaterial,
                RegionKind.Handle => HandleMaterial,
                _ => BodyMaterial
            };
            group.Children.Add(new GeometryModel3D { Geometry = geom, Material = mat, BackMaterial = mat });
        }
        group.Freeze();
        ModelVisual.Content = group;
    }

    private Model3D? BuildGrid()
    {
        double maxDim = _mesh is { Triangles.Count: > 0 } ? Math.Max(_radius * 2, 50) : 110;
        double spacing = maxDim <= 120 ? 10 : maxDim <= 230 ? 20 : 25;
        double extent = Math.Ceiling((maxDim * 0.62 + spacing * 1.2) / spacing) * spacing;
        var positions = new Point3DCollection();
        var indices = new Int32Collection();
        const double z = -0.25;
        double hw = Math.Max(0.14, maxDim * 0.0012);
        void AddLineQuad(double x0, double y0, double x1, double y1, double halfWidth)
        {
            var dx = x1 - x0; var dy = y1 - y0;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) return;
            double nx = -dy / len * halfWidth, ny = dx / len * halfWidth;
            int b = positions.Count;
            positions.Add(new Point3D(x0 + nx, y0 + ny, z)); positions.Add(new Point3D(x0 - nx, y0 - ny, z));
            positions.Add(new Point3D(x1 + nx, y1 + ny, z)); positions.Add(new Point3D(x1 - nx, y1 - ny, z));
            indices.Add(b); indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 1); indices.Add(b + 3); indices.Add(b + 2);
        }
        for (double v = -extent; v <= extent + 1e-6; v += spacing)
        {
            AddLineQuad(v, -extent, v, extent, hw);
            AddLineQuad(-extent, v, extent, v, hw);
        }
        var geom = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
        geom.Freeze();
        var mat = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x3B)));
        var axisMat = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(0x4B, 0x42, 0x30)));
        // A subtle brighter cross marking the X/Y axes.
        var group = new Model3DGroup();
        group.Children.Add(new GeometryModel3D(geom, mat) { BackMaterial = mat });
        var axisPositions = new Point3DCollection();
        var axisIndices = new Int32Collection();
        void AddAxis(double x0, double y0, double x1, double y1)
        {
            var dx = x1 - x0; var dy = y1 - y0; double len = Math.Sqrt(dx * dx + dy * dy); double nx = -dy / len * hw * 1.6, ny = dx / len * hw * 1.6;
            int b = axisPositions.Count;
            axisPositions.Add(new Point3D(x0 + nx, y0 + ny, z + 0.02)); axisPositions.Add(new Point3D(x0 - nx, y0 - ny, z + 0.02));
            axisPositions.Add(new Point3D(x1 + nx, y1 + ny, z + 0.02)); axisPositions.Add(new Point3D(x1 - nx, y1 - ny, z + 0.02));
            axisIndices.Add(b); axisIndices.Add(b + 1); axisIndices.Add(b + 2); axisIndices.Add(b + 1); axisIndices.Add(b + 3); axisIndices.Add(b + 2);
        }
        AddAxis(0, -extent, 0, extent); AddAxis(-extent, 0, extent, 0);
        var ag = new MeshGeometry3D { Positions = axisPositions, TriangleIndices = axisIndices }; ag.Freeze();
        group.Children.Add(new GeometryModel3D(ag, axisMat) { BackMaterial = axisMat });
        group.Freeze();
        return group;
    }

    private void UpdateCamera()
    {
        double yr = _yaw * Math.PI / 180.0, pr = _pitch * Math.PI / 180.0;
        var dir = new Vector3D(Math.Cos(pr) * Math.Cos(yr), Math.Cos(pr) * Math.Sin(yr), Math.Sin(pr));
        var pos = _target + dir * _distance;
        Camera.Position = pos;
        Camera.LookDirection = _target - pos;
        Camera.UpDirection = new Vector3D(0, 0, 1);

        var forward = -dir;
        var up = new Vector3D(0, 0, 1);
        var right = Vector3D.CrossProduct(forward, up);
        if (right.LengthSquared < 1e-9) right = new Vector3D(1, 0, 0);
        right.Normalize();
        var upCam = Vector3D.CrossProduct(right, forward);
        upCam.Normalize();
        _keyLight.Direction = (forward + right * 0.45 - upCam * 0.62);
        _fillLight.Direction = (forward * 0.8 - right * 0.75 + upCam * 0.1);
        _rimLight.Direction = (forward * 0.35 + right * 0.2 + upCam * 0.9);
        // Hide the floor grid when orbiting below the cutting plane so the underside (stamp reliefs) stays visible.
        GridVisual.Content = _showGrid && _pitch > -3 ? _gridModel : null;
    }

    private void HitArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Fit(); e.Handled = true; return; }
        _orbiting = true; _panning = false; _lastMouse = e.GetPosition(HitArea);
        HitArea.CaptureMouse();
        e.Handled = true;
    }

    private void HitArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _orbiting = false;
        if (!_panning) HitArea.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void HitArea_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _panning = true; _orbiting = false; _lastMouse = e.GetPosition(HitArea);
        HitArea.CaptureMouse();
        e.Handled = true;
    }

    private void HitArea_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _panning = false;
        if (!_orbiting) HitArea.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void HitArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            _panning = true; _orbiting = false; _lastMouse = e.GetPosition(HitArea);
            HitArea.CaptureMouse();
            e.Handled = true;
        }
    }

    private void HitArea_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && _panning) { _panning = false; HitArea.ReleaseMouseCapture(); e.Handled = true; }
    }

    private void HitArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_orbiting && !_panning) return;
        var pos = e.GetPosition(HitArea);
        double dx = pos.X - _lastMouse.X, dy = pos.Y - _lastMouse.Y;
        _lastMouse = pos;
        if (_orbiting)
        {
            _yaw -= dx * 0.45;
            _pitch = Math.Clamp(_pitch + dy * 0.35, -75, 86);
            UpdateCamera();
        }
        else if (_panning)
        {
            double yr = _yaw * Math.PI / 180.0, pr = _pitch * Math.PI / 180.0;
            var dir = new Vector3D(Math.Cos(pr) * Math.Cos(yr), Math.Cos(pr) * Math.Sin(yr), Math.Sin(pr));
            var forward = -dir;
            var right = Vector3D.CrossProduct(forward, new Vector3D(0, 0, 1)); right.Normalize();
            var upCam = Vector3D.CrossProduct(right, forward); upCam.Normalize();
            double k = _distance * 0.00135;
            _target += (-right * dx + upCam * dy) * k;
            _autoFrame = false;
            UpdateCamera();
        }
    }

    private void HitArea_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = Math.Exp(-e.Delta * 0.0011);
        double minDist = Math.Max(25, _radius * 1.15);
        double maxDist = Math.Max(600, _radius * 12);
        _distance = Math.Clamp(_distance * factor, minDist, maxDist);
        _autoFrame = false;
        UpdateCamera();
        e.Handled = true;
    }

    private static Material MakeMaterial(Color diffuse, double specularStrength, double specularPower, Color specularColor)
    {
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(new SolidColorBrush(diffuse)));
        if (specularStrength > 0)
        {
            byte alpha = (byte)Math.Clamp(specularColor.A * specularStrength * 1.6, 0, 255);
            group.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(alpha, specularColor.R, specularColor.G, specularColor.B)), specularPower));
        }
        group.Freeze();
        return group;
    }
}
