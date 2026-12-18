using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cortador3D.Controls;
using Cortador3D.Models;
using Cortador3D.Services;
using Microsoft.Win32;

namespace Cortador3D;

public partial class MainWindow
{
    // ================================================================== export / project
    private string DefaultExportBaseName()
    {
        string baseName = _sourceKind == SourceKind.Prompt
            ? "cortador_prompt"
            : string.IsNullOrEmpty(_sourcePath)
                ? "cortador"
                : Path.GetFileNameWithoutExtension(_sourcePath);
        foreach (char c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
        return baseName + "_cortador";
    }

    private void ExportStl_Click(object sender, RoutedEventArgs e) => ExportWithDialog("stl");
    private void Export3Mf_Click(object sender, RoutedEventArgs e) => ExportWithDialog("3mf");
    private void ExportObj_Click(object sender, RoutedEventArgs e) => ExportWithDialog("obj");

    /// <summary>Stamp cutters with relief ridges are rotated upside-down on export so the ridges print upwards
    /// from the plate (support-free). Cutters with a handle keep the normal orientation because the handle
    /// would end up on the build plate.</summary>
    private bool ShouldFlipStampForExport() =>
        _result is not null && Exporters.ShouldFlipStampForExport(_config, _result.Mesh);

    private void ExportWithDialog(string format)
    {
        if (_result is null || _result.Mesh.Triangles.Count == 0)
        {
            ShowBanner("Todavía no hay ninguna malla para exportar. Importa una fuente o crea el cortador con un prompt.", true);
            return;
        }
        if (_lastBuildError != null)
        {
            ShowBanner("Los parámetros actuales tienen un error; corrige el aviso antes de exportar.", true);
            return;
        }
        if (!_result.Validation.IsValid)
        {
            ShowBanner("La malla no es estanca; no se exportó el archivo. Ajusta los parámetros.", true);
            return;
        }
        string ext = format.ToLowerInvariant();
        string filter = format switch
        {
            "stl" => "Malla STL binaria (*.stl)|*.stl",
            "3mf" => "Proyecto 3D Manufacturing (*.3mf)|*.3mf",
            _ => "Wavefront OBJ (*.obj)|*.obj"
        };
        bool flip = ShouldFlipStampForExport();
        string suggestedName = DefaultExportBaseName() + (flip ? "_boca_abajo" : "") + "." + ext;
        var dlg = new SaveFileDialog
        {
            Title = $"Exportar {format.ToUpperInvariant()}{(flip ? " (boca abajo para imprimir)" : "")}",
            Filter = filter,
            DefaultExt = "." + ext,
            AddExtension = true,
            FileName = suggestedName,
            InitialDirectory = AppPaths.ExportsDir,
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            string path = dlg.FileName;
            var exportMesh = flip ? Exporters.ForUpsideDownPrint(_result.Mesh) : _result.Mesh;
            Exporters.Export(path, format, exportMesh, Path.GetFileNameWithoutExtension(path));
            long kb = Math.Max(1, new FileInfo(path).Length / 1024);
            string note = flip ? " · boca abajo para imprimir sin soportes" : "";
            ShowToast($"{format.ToUpperInvariant()} exportado{note} · {_result.Stats.TriangleCount:N0} triángulos · {kb:N0} KB", path, true);
        }
        catch (Exception ex)
        {
            ShowBanner($"No se pudo exportar el archivo: {ex.Message}", true);
        }
    }

    private void SaveProject_Click(object sender, RoutedEventArgs e) => SaveProject(forceDialog: false);

    private bool SaveProject(bool forceDialog)
    {
        string path = _projectPath;
        if (forceDialog || string.IsNullOrEmpty(path))
        {
            var dlg = new SaveFileDialog
            {
                Title = "Guardar proyecto",
                Filter = "Proyecto Cortador3D (*.cortador3d)|*.cortador3d",
                DefaultExt = ProjectStore.Extension,
                AddExtension = true,
                FileName = (string.IsNullOrEmpty(_projectPath)
                    ? (_sourceKind == SourceKind.Prompt
                        ? "cortador_prompt"
                        : string.IsNullOrEmpty(_sourcePath) ? "mi_cortador" : Path.GetFileNameWithoutExtension(_sourcePath))
                    : Path.GetFileNameWithoutExtension(_projectPath)) + ProjectStore.Extension,
                InitialDirectory = AppPaths.DataDir,
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            var project = new ProjectFile
            {
                SourceType = _sourceKind switch { SourceKind.Image => "image", SourceKind.Model3D => "model", SourceKind.Prompt => "prompt", _ => "none" },
                SourcePath = _sourcePath,
                Config = _config.Clone(),
                GeometrySvg = _aiSvgText,
                GeometrySummary = _aiSvgSummary
            };
            ProjectStore.Save(path, project);
            _projectPath = path;
            _dirty = false;
            DirtyDot.Visibility = Visibility.Collapsed;
            ProjectNameText.Text = Path.GetFileNameWithoutExtension(path);
            ShowToast("Proyecto guardado", path, true);
            return true;
        }
        catch (Exception ex)
        {
            ShowBanner($"No se pudo guardar el proyecto: {ex.Message}", true);
            return false;
        }
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Abrir proyecto",
            Filter = "Proyecto Cortador3D (*.cortador3d)|*.cortador3d|Todos los archivos|*.*",
            CheckFileExists = true,
            InitialDirectory = AppPaths.DataDir
        };
        if (dlg.ShowDialog(this) != true) return;
        await LoadProjectAsync(dlg.FileName);
    }

    private async Task LoadProjectAsync(string path)
    {
        try
        {
            var project = ProjectStore.Load(path);
            _loadingProject = true;
            _loadVersion++;
            _buildVersion++;
            _aiGeomCts?.Cancel();
            SetBusy(false);
            _buildTimer.Stop();
            _config.CopyFrom(project.Config);
            SyncCombosFromConfig();
            _loadingProject = false;
            _projectPath = path;
            ProjectNameText.Text = Path.GetFileNameWithoutExtension(path);
            _dirty = false;
            DirtyDot.Visibility = Visibility.Collapsed;
            _result = null;
            _shape = null;
            _sourceKind = SourceKind.None;
            _sourcePath = "";
            _aiSvgSourcePath = "";
            _aiSvgText = "";
            _aiSvgSummary = "";
            _aiSvgDetailRetryDone = false;
            ForgetBanner();
            UpdateOptionAvailability();
            UpdateSourceUi();
            UpdateStatsUi(null);
            Viewport3DControl.SetMesh(null, true);
            ContourPreviewControl.SetData(null, _config);
            UpdateAiContextCard();
            if (string.Equals(project.SourceType, "prompt", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(project.GeometrySvg))
            {
                await ApplyStoredGeometryAsync(project.GeometrySvg, project.GeometrySummary, SourceKind.Prompt, "", markDirty: false);
            }
            else if (!string.IsNullOrEmpty(project.SourcePath))
            {
                if (File.Exists(project.SourcePath))
                {
                    if (!string.IsNullOrWhiteSpace(project.GeometrySvg))
                    {
                        _aiSvgSourcePath = project.SourcePath;
                        _aiSvgText = project.GeometrySvg;
                        _aiSvgSummary = project.GeometrySummary;
                        _aiSvgDetailRetryDone = true;
                    }
                    await LoadSourceAsync(project.SourcePath, markDirty: false);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(project.GeometrySvg))
                    {
                        await ApplyStoredGeometryAsync(project.GeometrySvg, project.GeometrySummary, SourceKind.Prompt, "", markDirty: false);
                        ShowBanner($"No se encontró la fuente original ({project.SourcePath}), pero se recuperó la geometría SVG guardada. Puedes seguir editándola con prompts.", false);
                    }
                    else
                    {
                        ShowBanner($"El proyecto se cargó, pero no se encontró la fuente original: {project.SourcePath}. Vuelve a importar el archivo; tus parámetros se conservan.", true);
                    }
                }
            }
            _dirty = false;
            DirtyDot.Visibility = Visibility.Collapsed;
            if (_lastBuildError is null) ShowToast("Proyecto abierto", path, true);
        }
        catch (Exception ex)
        {
            _loadingProject = false;
            ShowBanner($"No se pudo abrir el proyecto: {ex.Message}", true);
        }
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (_dirty)
        {
            var res = MessageBox.Show(this, "Hay cambios sin guardar. ¿Quieres guardarlos antes de empezar un proyecto nuevo?", "Cortador3D Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (res == MessageBoxResult.Cancel) return;
            if (res == MessageBoxResult.Yes && !SaveProject(forceDialog: false)) return;
        }
        _loadingProject = true;
        _loadVersion++;
        _buildVersion++;
        _buildTimer.Stop();
        _aiGeomCts?.Cancel();
        SetBusy(false);
        _config.CopyFrom(new CutterConfig());
        SyncCombosFromConfig();
        _loadingProject = false;
        _projectPath = "";
        _projectNameReset();
        DirtyDot.Visibility = Visibility.Collapsed;
        _dirty = false;
        _sourceKind = SourceKind.None; _sourcePath = ""; _shape = null; _result = null; _lastBuildError = null;
        _aiSvgSourcePath = ""; _aiSvgText = ""; _aiSvgSummary = ""; _aiSvgDetailRetryDone = false;
        ForgetBanner();
        UpdateSourceUi();
        UpdateOptionAvailability();
        UpdateStatsUi(null);
        Viewport3DControl.SetMesh(null, true);
        ContourPreviewControl.SetData(null, _config);
        UpdateAiContextCard();
        _exampleIndex = 0;
    }

    private void _projectNameReset() => ProjectNameText.Text = "Proyecto sin título";
}
