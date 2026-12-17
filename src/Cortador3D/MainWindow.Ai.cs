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

    private const string WelcomeMessage =
        "¡Hola! 👋 Soy tu asistente de Cortador3D Studio. El cortador se genera en tu equipo sin IA; yo solo te ayudo con los parámetros: puedo recomendarte ajustes de impresión, revisar si el diseño es imprimible o aplicar cambios (por ejemplo, «añade un asa» o «activa el sello»). ¿Qué quieres hacer?";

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
                ? "Asistente en espera · la generación del cortador es local y no usa IA"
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
        sb.Append(_sourceKind == SourceKind.Image ? "Imagen" : "Modelo 3D").Append(" · ").Append(System.IO.Path.GetFileName(_sourcePath));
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
                AddAssistantMessage("No pude conectar con el asistente: " + _ai.DetailText + " La generación del cortador sigue funcionando localmente sin IA. Puedes revisar la conexión en Ajustes de IA (⚙).");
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
        _config.TargetWidthMm = Math.Clamp(_config.TargetWidthMm, 30, 160);
        _config.SmoothingLevel = Math.Clamp(_config.SmoothingLevel, 0, 4);
        _config.SimplifyToleranceMm = Math.Clamp(_config.SimplifyToleranceMm, 0.02, 0.5);
        _config.MinIslandAreaMm2 = Math.Clamp(_config.MinIslandAreaMm2, 0, 150);
        _config.Threshold = Math.Clamp(_config.Threshold, 0, 255);
        _config.CleanupRadiusPx = Math.Clamp(_config.CleanupRadiusPx, 0, 4);
        _config.ModelResolution = Math.Clamp(_config.ModelResolution, 128, 1024);
        _config.ModelRotationDeg = Math.Clamp(_config.ModelRotationDeg, 0, 180);
        _config.CutHeightMm = Math.Clamp(_config.CutHeightMm, 8, 45);
        _config.WallThicknessMm = Math.Clamp(_config.WallThicknessMm, 0.8, 4);
        _config.EdgeBevelWidthMm = Math.Clamp(_config.EdgeBevelWidthMm, 0, 1.5);
        _config.EdgeBevelHeightMm = Math.Clamp(_config.EdgeBevelHeightMm, 0.2, 5);
        _config.FlangeWidthMm = Math.Clamp(_config.FlangeWidthMm, 0.5, 8);
        _config.FlangeThicknessMm = Math.Clamp(_config.FlangeThicknessMm, 0.8, 6);
        _config.StampRecessMm = Math.Clamp(_config.StampRecessMm, 1, 15);
        _config.StampPlateThicknessMm = Math.Clamp(_config.StampPlateThicknessMm, 0.8, 4);
        _config.DetailThreshold = Math.Clamp(_config.DetailThreshold, 0, 255);
        _config.DetailHeightMm = Math.Clamp(_config.DetailHeightMm, 0.4, 3);
        _config.DetailWidthMm = Math.Clamp(_config.DetailWidthMm, 0.8, 4);
        _config.DetailMarginMm = Math.Clamp(_config.DetailMarginMm, 0, 6);
        _config.DetailSimplifyMm = Math.Clamp(_config.DetailSimplifyMm, 0.05, 0.5);
        _config.HandleHeightMm = Math.Clamp(_config.HandleHeightMm, 5, 35);
        _config.HandleDiameterMm = Math.Clamp(_config.HandleDiameterMm, 3, 12);
        _config.HandleAngleDeg = Math.Clamp(_config.HandleAngleDeg, 0, 180);
        _config.HandleFootLiftMm = Math.Clamp(_config.HandleFootLiftMm, 0.3, 3);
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
        BaseUrlBox.Text = s.OpenAiBaseUrl;
        ModelBox.Text = s.OpenAiModel;
        ApiKeyBox.Password = s.OpenAiApiKey;
        _loadingAiSettings = false;
        UpdateProviderPanels();
        UpdateOpenCodeStatusBox();
        AiTestStatusBox.Visibility = Visibility.Collapsed;
        ModalOverlay.Visibility = Visibility.Visible;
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
