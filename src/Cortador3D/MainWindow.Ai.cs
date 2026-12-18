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
    private AiService? _ai;
    private CancellationTokenSource? _aiCts;
    private bool _aiBusy;
    private bool _aiPanelOpen = true;
    private bool _aiWelcomeShown;
    private bool _loadingAiSettings;
    private bool _aiStarted;
    private Task? _aiInitTask;
    private StackPanel? _typingRow;
    private TextBlock? _typingText;
    private bool _loadingOpenCodeModels;

    private sealed class AiModelChoice(string key, string label)
    {
        public string Key { get; } = key;
        public string Label { get; } = label;
        public override string ToString() => Label;
    }

    private const string WelcomeMessage =
        "¡Hola! 👋 Soy tu asistente de Cortador3D Studio. Para crear o editar la forma usa la tarjeta «Diseño con prompt» del panel izquierdo; aquí puedo recomendarte ajustes de impresión o aplicar cambios de parámetros (por ejemplo, «añade un asa» o «activa el sello»). ¿Qué quieres hacer?";

    private void InitializeAi()
    {
        _ai = new AiService(AiSettingsStore.Load());
        _ai.StateChanged += () => Dispatcher.BeginInvoke(new Action(UpdateAiStatusUi));
        _aiStarted = false;
        _aiInitTask = null;
        UpdateAiStatusUi();
    }

    /// <summary>
    /// Starts the assistant on first use (first chat message, suggestion or connection test). Nothing in the
    /// image/model → cutter pipeline calls this method: generating cutters is 100% local and AI-free.
    /// </summary>
    private async Task EnsureAiStartedAsync()
    {
        if (_ai == null || _ai.IsConnected) return;
        if (_aiInitTask != null) { try { await _aiInitTask; } catch { } return; }
        _aiInitTask = StartAiCoreAsync();
        try { await _aiInitTask; } catch { }
    }

    private async Task StartAiCoreAsync()
    {
        try
        {
            UpdateAiStatusUi();
            if (_ai != null) await _ai.InitializeAsync();
            _aiStarted = _ai?.IsConnected == true;
        }
        finally
        {
            _aiInitTask = null;
            UpdateAiStatusUi();
        }
    }

    private void ShutdownAi()
    {
        try { _aiCts?.Cancel(); } catch { }
        try { _ai?.Dispose(); } catch { }
    }

    private void ToggleAiPanel_Click(object sender, RoutedEventArgs e)
    {
        _aiPanelOpen = !_aiPanelOpen;
        AiColumn.Width = _aiPanelOpen ? new GridLength(390) : new GridLength(0);
        AiPanel.Visibility = _aiPanelOpen ? Visibility.Visible : Visibility.Collapsed;
        Toast.Margin = new Thickness(0, 0, _aiPanelOpen ? 414 : 24, 86);
        if (_aiPanelOpen) ScrollChatToEnd();
    }

    private void UpdateAiStatusUi()
    {
        if (_ai == null || AiStatusText == null) return;
        var accent = (Brush)FindResource("AccentBrush");
        var success = (Brush)FindResource("SuccessBrush");
        var danger = (Brush)FindResource("DangerBrush");
        var muted = new SolidColorBrush(Color.FromRgb(0x70, 0x73, 0x7C));
        if (_ai.IsConnected)
        {
            AiStatusDot.Fill = success;
            AiTitleStatusDot.Fill = success;
            AiStatusText.Text = _ai.StatusText;
            AiStatusText.ToolTip = _ai.DetailText;
            AiFooterText.Text = "Conectado a OpenCode en tu equipo · Enter envía · Shift+Enter nueva línea";
            if (!_aiWelcomeShown)
            {
                _aiWelcomeShown = true;
                if (AiMessagesPanel.Children.Count == 0) AddAssistantMessage(WelcomeMessage);
            }
        }
        else
        {
            bool connecting = _ai.StatusText.Contains("Conectando", StringComparison.OrdinalIgnoreCase) || _ai.StatusText.Contains("Iniciando", StringComparison.OrdinalIgnoreCase)
                              || (_aiInitTask != null && !string.Equals(_ai.StatusText, "OpenCode no encontrado", StringComparison.OrdinalIgnoreCase));
            bool waiting = !connecting && !_aiStarted && _aiInitTask == null && _ai.StatusText.Contains("espera", StringComparison.OrdinalIgnoreCase);
            var dot = connecting ? accent : waiting ? accent : danger;
            AiStatusDot.Fill = dot;
            AiTitleStatusDot.Fill = dot;
            AiStatusText.Text = _ai.StatusText;
            AiStatusText.ToolTip = _ai.DetailText;
            AiFooterText.Text = waiting
                ? "Asistente en espera · la geometría del cortador se diseña con OpenCode local"
                : connecting
                    ? "Iniciando el servidor local de OpenCode…"
                    : "Sin conexión · abre Ajustes de IA (⚙) para conectar";
        }
        if (ModalOverlay.Visibility == Visibility.Visible) UpdateOpenCodeStatusBox();
    }

    private void UpdateAiContextCard()
    {
        if (AiContextText == null) return;
        if (_shape == null || _sourceKind == SourceKind.None)
        {
            AiContextText.Text = "Aún no hay ningún diseño cargado. Importa una imagen o un modelo 3D para que el asistente vea tus parámetros y la malla.";
            return;
        }
        var sb = new StringBuilder();
        if (_sourceKind == SourceKind.Prompt)
            sb.Append("Diseño creado con prompt");
        else
            sb.Append(_sourceKind == SourceKind.Image ? "Imagen" : "Modelo 3D")
                .Append(" · ").Append(System.IO.Path.GetFileName(_sourcePath));
        if (_result != null)
        {
            var s = _result.Stats;
            sb.Append($"\n{s.WidthMm:0.#} × {s.DepthMm:0.#} × {s.HeightMm:0.#} mm · {s.TriangleCount:N0} triángulos · {(s.Watertight ? "estanco" : "revisar malla")}");
        }
        else if (!string.IsNullOrEmpty(_lastBuildError))
        {
            sb.Append("\n⚠ Error de generación: ").Append(_lastBuildError!.Length > 110 ? _lastBuildError[..110] + "…" : _lastBuildError);
        }
        sb.Append($"\nPared {_config.WallThicknessMm:0.0} mm · alto {_config.CutHeightMm:0.#} mm · {_config.EdgeStyle.ToDisplay().Split('(')[0].Trim().ToLowerInvariant()}");
        sb.Append(_config.FlangeEnabled ? " · con reborde" : " · sin reborde");
        sb.Append(_config.StampEnabled ? " · con sello" : " · sin sello");
        sb.Append(_config.HandleType != HandleType.None ? " · con asa" : " · sin asa");
        AiContextText.Text = sb.ToString();
    }

    // ------------------------------------------------------------------ message rendering
    private static string CleanDisplayText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = text.Replace("**", "").Replace("__", "").Replace("### ", "").Replace("## ", "");
        t = t.Replace("`", "");
        return t.Trim();
    }

    private static SolidColorBrush B(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private void ScrollChatToEnd()
    {
        Dispatcher.BeginInvoke(new Action(() => { try { AiScroll.ScrollToEnd(); } catch { } }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private Border CreateBubble(string text, bool isUser, Dictionary<string, object?>? patch)
    {
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(12, 9, 12, 9),
            MaxWidth = isUser ? 288 : 302,
            Background = isUser ? new SolidColorBrush(Color.FromRgb(0x2E, 0x27, 0x19)) : new SolidColorBrush(Color.FromRgb(0x24, 0x26, 0x2E)),
            BorderBrush = isUser ? new SolidColorBrush(Color.FromRgb(0x5A, 0x48, 0x25)) : new SolidColorBrush(Color.FromRgb(0x35, 0x39, 0x46)),
            BorderThickness = new Thickness(1)
        };
        var stack = new StackPanel();
        var tb = new TextBlock
        {
            Text = CleanDisplayText(text),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = (Brush)FindResource("TextPrimary")
        };
        stack.Children.Add(tb);
        if (patch is { Count: > 0 })
        {
            var btn = new Button
            {
                Style = (Style)FindResource("SoftButton"),
                Content = $"Aplicar {patch.Count} cambio{(patch.Count == 1 ? "" : "s")}",
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 9, 0, 0),
                Padding = new Thickness(11, 6, 11, 6),
                FontSize = 11.5
            };
            btn.Click += (_, _) => ApplyAiPatch(patch, btn);
            stack.Children.Add(btn);
            var note = new TextBlock
            {
                Text = "Propuesta del asistente · revísala antes de exportar",
                FontSize = 10.5,
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(0, 5, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(note);
        }
        bubble.Child = stack;
        return bubble;
    }

    private Grid WrapMessageRow(UIElement content, bool isUser, bool withAvatar)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        if (isUser)
        {
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right);
            row.Children.Add(content);
            return row;
        }
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        if (withAvatar)
        {
            var avatar = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x25, 0x45)),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 8, 0),
                Child = new System.Windows.Shapes.Path
                {
                    Data = (Geometry)FindResource("IconSparkle"),
                    Fill = (Brush)FindResource("AiBrush"),
                    Stretch = Stretch.Uniform, Width = 11, Height = 11,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            line.Children.Add(avatar);
        }
        line.Children.Add(content);
        row.Children.Add(line);
        return row;
    }

    private void AddUserMessage(string text)
    {
        var bubble = CreateBubble(text, true, null);
        AiMessagesPanel.Children.Add(WrapMessageRow(bubble, true, false));
        ScrollChatToEnd();
    }

    private void AddAssistantMessage(string text, Dictionary<string, object?>? patch = null)
    {
        if (string.IsNullOrWhiteSpace(text) && (patch == null || patch.Count == 0)) return;
        var bubble = CreateBubble(text, false, patch);
        AiMessagesPanel.Children.Add(WrapMessageRow(bubble, false, true));
        ScrollChatToEnd();
    }

    private void AddTypingIndicator()
    {
        _typingText = new TextBlock
        {
            Text = "Pensando…",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = (Brush)FindResource("TextSecondary")
        };
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(12, 9, 12, 9),
            MaxWidth = 302,
            Background = new SolidColorBrush(Color.FromRgb(0x24, 0x26, 0x2E)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x35, 0x39, 0x46)),
            BorderThickness = new Thickness(1),
            Child = _typingText
        };
        _typingRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        var avatar = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x25, 0x45)),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 8, 0),
            Child = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("IconSparkle"), Fill = (Brush)FindResource("AiBrush"),
                Stretch = Stretch.Uniform, Width = 11, Height = 11,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        _typingRow.Children.Add(avatar);
        _typingRow.Children.Add(bubble);
        AiMessagesPanel.Children.Add(_typingRow);
        ScrollChatToEnd();
    }

    private void RemoveTypingIndicator()
    {
        if (_typingRow != null)
        {
            AiMessagesPanel.Children.Remove(_typingRow);
            _typingRow = null; _typingText = null;
        }
    }

    // ------------------------------------------------------------------ sending chat
    private async Task<AiReply?> SendAiAsync(string rawText)
    {
        string text = (rawText ?? "").Trim();
        if (text.Length == 0 || _aiBusy || _ai == null) return null;
        AddUserMessage(text);
        AiInputBox.Text = "";
        _aiBusy = true;
        AiSendButton.IsEnabled = false;
        AddTypingIndicator();
        if (!_ai.IsConnected)
        {
            if (_typingText != null) _typingText.Text = "Conectando con el asistente…";
            await EnsureAiStartedAsync();
            if (!_ai.IsConnected)
            {
                RemoveTypingIndicator();
                _aiBusy = false;
                AiSendButton.IsEnabled = true;
                UpdateAiStatusUi();
                AddAssistantMessage("No pude conectar con el asistente: " + _ai.DetailText + " La generación de geometría con IA necesita OpenCode local conectado. Puedes revisar la conexión en Ajustes de IA (⚙).");
                return null;
            }
            if (_typingText != null) _typingText.Text = "Pensando…";
        }
        AiStatusText.Text = "Pensando…";
        string context = BuildProjectContext();
        _aiCts = new CancellationTokenSource();
        AiReply reply;
        try
        {
            reply = await _ai.SendAsync(text, context, partial =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_typingText != null && !string.IsNullOrWhiteSpace(partial))
                        _typingText.Text = CleanDisplayText(partial);
                }));
            }, _aiCts.Token);
        }
        catch (Exception ex)
        {
            reply = new AiReply { Error = ex.Message };
        }
        finally
        {
            RemoveTypingIndicator();
            _aiBusy = false;
            AiSendButton.IsEnabled = true;
            try { _aiCts?.Dispose(); } catch { }
            _aiCts = null;
            UpdateAiStatusUi();
        }
        if (!reply.Ok)
        {
            AddAssistantMessage("No pude completar la consulta: " + reply.Error);
        }
        else if (string.IsNullOrWhiteSpace(reply.Text) && reply.Patch is null)
        {
            AddAssistantMessage("El asistente no devolvió ninguna respuesta. Inténtalo de nuevo.");
        }
        else
        {
            AddAssistantMessage(reply.Text, reply.Patch);
        }
        return reply;
    }

    private void ApplyAiPatch(Dictionary<string, object?> patch, Button sourceButton)
    {
        var applied = _config.ApplyPartial(patch);
        if (applied.Count == 0)
        {
            ShowToast("La propuesta no contenía cambios aplicables.", "", false);
            return;
        }
        ClampConfigToUiRanges();
        sourceButton.Content = $"Aplicados {applied.Count} cambios ✓";
        sourceButton.IsEnabled = false;
        ShowToast($"Cambios aplicados: {string.Join(", ", applied)}", "", true);
    }

    private void ClampConfigToUiRanges()
    {
        _config.ClampToUiRanges();
    }

    private void AiSend_Click(object sender, RoutedEventArgs e)
    {
        _ = SendAiAsync(AiInputBox.Text);
    }

    private void AiSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string prompt) _ = SendAiAsync(prompt);
    }

    private void AiInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AiPlaceholder != null) AiPlaceholder.Visibility = string.IsNullOrEmpty(AiInputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AiInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SendAiAsync(AiInputBox.Text);
        }
    }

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
