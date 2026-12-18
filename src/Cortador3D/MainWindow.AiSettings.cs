using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Cortador3D.Models;
using Cortador3D.Services;
using Microsoft.Win32;

namespace Cortador3D;

public partial class MainWindow
{
    // ------------------------------------------------------------------ AI settings modal
    private void OpenAiSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_ai == null) return;
        var s = _ai.Settings;
        _loadingAiSettings = true;
        ProviderOpenCodeRadio.IsChecked = s.Provider != "openai";
        ProviderOpenAiRadio.IsChecked = s.Provider == "openai";
        CliPathBox.Text = s.OpenCodeCliPath;
        PopulateGeometryModelChoices(new[] { s.OpenCodeGeometryModel }, s.OpenCodeGeometryModel, "Cargando catálogo de modelos de OpenCode…");
        BaseUrlBox.Text = s.OpenAiBaseUrl;
        ModelBox.Text = s.OpenAiModel;
        ApiKeyBox.Password = s.OpenAiApiKey;
        _loadingAiSettings = false;
        UpdateProviderPanels();
        UpdateOpenCodeStatusBox();
        AiTestStatusBox.Visibility = Visibility.Collapsed;
        ModalOverlay.Visibility = Visibility.Visible;
        _ = LoadOpenCodeModelsAsync(s.OpenCodeGeometryModel);
    }

    private string GetSelectedGeometryModel()
    {
        if (OpenCodeGeometryModelCombo?.SelectedItem is AiModelChoice choice && !string.IsNullOrWhiteSpace(choice.Key))
            return choice.Key;
        return AiService.DefaultGeometryModel;
    }

    private void PopulateGeometryModelChoices(IEnumerable<string> modelKeys, string selectedKey, string hint)
    {
        var choices = new List<AiModelChoice>();
        foreach (string key in modelKeys)
        {
            string trimmed = key?.Trim() ?? "";
            if (trimmed.Length == 0) continue;
            if (choices.Any(c => string.Equals(c.Key, trimmed, StringComparison.OrdinalIgnoreCase))) continue;
            choices.Add(new AiModelChoice(trimmed, trimmed));
        }
        SetGeometryModelChoices(choices, selectedKey, hint, includeRecommended: true);
    }

    private void SetGeometryModelChoices(List<AiModelChoice> choices, string? selectedKey, string hint, bool includeRecommended)
    {
        if (OpenCodeGeometryModelCombo == null) return;
        if (includeRecommended)
        {
            choices.Insert(0, new AiModelChoice(AiService.DefaultGeometryModel,
                $"★ Recomendado · {AiService.RecommendedGeometryModelLabel} · {AiService.DefaultGeometryModel}"));
        }
        string selected = (selectedKey ?? "").Trim();
        if (selected.Length == 0) selected = AiService.DefaultGeometryModel;
        if (!choices.Any(c => string.Equals(c.Key, selected, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new AiModelChoice(selected, $"Actual · {selected}"));

        _loadingAiSettings = true;
        try
        {
            OpenCodeGeometryModelCombo.ItemsSource = choices;
            var match = choices.FirstOrDefault(c => string.Equals(c.Key, selected, StringComparison.OrdinalIgnoreCase));
            OpenCodeGeometryModelCombo.SelectedItem = match ?? choices[0];
        }
        finally { _loadingAiSettings = false; }
        if (OpenCodeModelsHint != null)
        {
            OpenCodeModelsHint.Text = hint;
            OpenCodeModelsHint.ToolTip = choices.Count > 1 ? $"{choices.Count - 1} modelos disponibles" : null;
        }
    }

    private async Task LoadOpenCodeModelsAsync(string? selectedKey)
    {
        if (OpenCodeGeometryModelCombo == null || _loadingOpenCodeModels) return;
        _loadingOpenCodeModels = true;
        string cliPath = CliPathBox?.Text?.Trim() ?? "";
        selectedKey ??= GetSelectedGeometryModel();
        if (RefreshModelsButton != null) RefreshModelsButton.IsEnabled = false;
        if (OpenCodeModelsHint != null) OpenCodeModelsHint.Text = "Cargando catálogo de modelos de OpenCode…";
        try
        {
            var settings = new AiSettings { Provider = "opencode", OpenCodeCliPath = cliPath };
            var models = await AiService.ListOpenCodeModelsAsync(settings, visionOnly: true);
            var choices = new List<AiModelChoice>();
            foreach (var m in models)
            {
                string variants = m.Variants.Count > 0 ? $" · variantes: {string.Join("/", m.Variants.Take(6))}" : "";
                choices.Add(new AiModelChoice(m.Key, $"{m.Name} · {m.Key}{variants}"));
            }
            string hint = models.Count > 0
                ? $"★ El recomendado (GPT-5.6 Luna rápido) tarda ~10 s y diseña mejor la silueta. {models.Count} modelos con visión disponibles en tu OpenCode."
                : "No se encontró ningún modelo con visión en el catálogo de OpenCode; se muestra el modelo recomendado.";
            SetGeometryModelChoices(choices, selectedKey, hint, includeRecommended: true);
        }
        catch (Exception ex)
        {
            string msg = ex.Message.Length > 160 ? ex.Message[..160] + "…" : ex.Message;
            var choices = new List<AiModelChoice>();
            SetGeometryModelChoices(choices, selectedKey,
                "No se pudo cargar el catálogo de OpenCode (" + msg + "). Se usará el modelo recomendado.",
                includeRecommended: true);
        }
        finally
        {
            _loadingOpenCodeModels = false;
            if (RefreshModelsButton != null) RefreshModelsButton.IsEnabled = true;
        }
    }

    private async void RefreshModels_Click(object sender, RoutedEventArgs e)
    {
        await LoadOpenCodeModelsAsync(GetSelectedGeometryModel());
    }

    private void CloseAiSettings_Click(object sender, RoutedEventArgs e)
    {
        ModalOverlay.Visibility = Visibility.Collapsed;
    }

    private void ProviderRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingAiSettings || OpenCodePanel == null) return;
        UpdateProviderPanels();
    }

    private void UpdateProviderPanels()
    {
        bool opencode = ProviderOpenCodeRadio.IsChecked == true;
        OpenCodePanel.Visibility = opencode ? Visibility.Visible : Visibility.Collapsed;
        OpenAiPanel.Visibility = opencode ? Visibility.Collapsed : Visibility.Visible;
        AiTestStatusBox.Visibility = Visibility.Collapsed;
    }

    private AiSettings BuildSettingsFromForm()
    {
        bool openai = ProviderOpenAiRadio.IsChecked == true;
        return new AiSettings
        {
            Provider = openai ? "openai" : "opencode",
            OpenCodeCliPath = CliPathBox.Text.Trim(),
            OpenCodeGeometryModel = GetSelectedGeometryModel(),
            OpenAiBaseUrl = string.IsNullOrWhiteSpace(BaseUrlBox.Text) ? "https://api.openai.com/v1" : BaseUrlBox.Text.Trim(),
            OpenAiModel = ModelBox.Text.Trim(),
            OpenAiApiKey = ApiKeyBox.Password.Trim()
        };
    }

    private void UpdateOpenCodeStatusBox()
    {
        if (_ai == null || OpenCodeStatusTitle == null) return;
        OpenCodeStatusTitle.Text = _ai.StatusText;
        OpenCodeStatusDetail.Text = _ai.DetailText;
        var success = (Brush)FindResource("SuccessBrush");
        var danger = (Brush)FindResource("DangerBrush");
        var accent = (Brush)FindResource("AccentBrush");
        bool connecting = _ai.StatusText.Contains("Conectando", StringComparison.OrdinalIgnoreCase) || _ai.StatusText.Contains("Iniciando", StringComparison.OrdinalIgnoreCase);
        bool waiting = !connecting && _ai.StatusText.Contains("espera", StringComparison.OrdinalIgnoreCase);
        OpenCodeStatusDot.Fill = _ai.IsConnected ? success : connecting || waiting ? accent : danger;
    }

    private void SetAiTestStatus(string message, bool ok)
    {
        AiTestStatusBox.Visibility = Visibility.Visible;
        AiTestStatusText.Text = message;
        AiTestStatusText.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
    }

    private void BrowseCli_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Seleccionar opencode-cli.exe",
            Filter = "OpenCode CLI (opencode-cli.exe; opencode.exe)|opencode-cli.exe;opencode.exe|Ejecutables|*.exe|Todos los archivos|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true) CliPathBox.Text = dlg.FileName;
    }

    private async void TestAi_Click(object sender, RoutedEventArgs e)
    {
        if (_ai == null) return;
        var s = BuildSettingsFromForm();
        AiTestStatusBox.Visibility = Visibility.Visible;
        AiTestStatusText.Foreground = (Brush)FindResource("TextSecondary");
        if (s.Provider == "openai")
        {
            if (string.IsNullOrWhiteSpace(s.OpenAiBaseUrl) || string.IsNullOrWhiteSpace(s.OpenAiModel) || string.IsNullOrWhiteSpace(s.OpenAiApiKey))
            {
                SetAiTestStatus("Completa la URL base, el modelo y la clave API antes de probar.", false);
                return;
            }
            SetAiTestStatus("Probando la API compatible con OpenAI…", true);
            bool ok = await _ai.TestOpenAiAsync(s);
            SetAiTestStatus(ok ? "✓ Conexión correcta. El modelo respondió a la petición de prueba." : "No se pudo conectar. Revisa la URL, el modelo y la clave API (o la conectividad de red).", ok);
        }
        else
        {
            string? cli = AiService.DiscoverOpenCodeCli(s.OpenCodeCliPath);
            if (cli is null)
            {
                SetAiTestStatus("No se encontró opencode-cli.exe. Instala OpenCode o selecciona la ruta del ejecutable.", false);
                return;
            }
            SetAiTestStatus("Iniciando OpenCode local y comprobando la conexión…", true);
            await _ai.ApplySettingsAsync(s);
            _aiStarted = _ai.IsConnected;
            _aiInitTask = null;
            UpdateAiStatusUi();
            UpdateOpenCodeStatusBox();
            if (_ai.IsConnected) SetAiTestStatus("✓ " + _ai.DetailText, true);
            else SetAiTestStatus("No se pudo conectar: " + _ai.DetailText, false);
        }
    }

    private async void SaveAiSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_ai == null) return;
        var s = BuildSettingsFromForm();
        if (s.Provider == "openai" && (string.IsNullOrWhiteSpace(s.OpenAiBaseUrl) || string.IsNullOrWhiteSpace(s.OpenAiModel) || string.IsNullOrWhiteSpace(s.OpenAiApiKey)))
        {
            SetAiTestStatus("Completa la URL base, el modelo y la clave API para usar este proveedor.", false);
            return;
        }
        AiTestStatusBox.Visibility = Visibility.Visible;
        AiTestStatusText.Foreground = (Brush)FindResource("TextSecondary");
        AiTestStatusText.Text = s.Provider == "openai" ? "Guardando ajustes…" : "Guardando e iniciando OpenCode local…";
        await _ai.ApplySettingsAsync(s);
        _aiStarted = _ai.IsConnected;
        _aiInitTask = null;
        UpdateAiStatusUi();
        UpdateOpenCodeStatusBox();
        if (_ai.IsConnected)
        {
            ModalOverlay.Visibility = Visibility.Collapsed;
            ShowToast("Ajustes de IA guardados · " + _ai.StatusText, "", true);
        }
        else
        {
            SetAiTestStatus("No se pudo conectar: " + _ai.DetailText, false);
        }
    }
}
