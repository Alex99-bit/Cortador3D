using System.Diagnostics;
using System.Drawing;

namespace Cortador3D.Launcher;

internal sealed class LauncherForm : Form
{
    private readonly LauncherInstaller _installer = new();
    private readonly GitHubReleaseClient _releaseClient = new();
    private readonly Label _status = new();
    private readonly Label _installedVersion = new();
    private readonly Label _latestVersion = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _primaryButton = new();
    private readonly Button _openButton = new();
    private readonly Button _checkButton = new();
    private readonly LinkLabel _releaseLink = new();
    private readonly CancellationTokenSource _lifetime = new();
    private ReleaseInfo? _release;
    private InstalledApp? _installed;
    private bool _busy;
    private bool _checked;

    public LauncherForm()
    {
        Text = "Cortador3D Studio · Launcher";
        Width = 560;
        Height = 400;
        MinimumSize = new Size(520, 360);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(25, 27, 33);
        ForeColor = Color.FromArgb(237, 233, 226);
        Font = new Font("Segoe UI", 10);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;

        var title = new Label
        {
            Text = "Cortador3D Studio",
            Font = new Font("Segoe UI Semibold", 21, FontStyle.Bold),
            ForeColor = Color.FromArgb(255, 195, 86),
            AutoSize = true,
            Location = new Point(28, 24)
        };
        var subtitle = new Label
        {
            Text = "Launcher · instala, actualiza y abre la aplicación",
            ForeColor = Color.FromArgb(178, 181, 190),
            AutoSize = true,
            Location = new Point(31, 65)
        };
        var card = new Panel
        {
            BackColor = Color.FromArgb(35, 38, 46),
            Location = new Point(28, 110),
            Size = new Size(488, 125),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        card.Controls.Add(MakeCaption("INSTALADA", 18, 19));
        card.Controls.Add(MakeCaption("ÚLTIMA VERSIÓN", 18, 66));
        _installedVersion.SetBounds(160, 17, 300, 28);
        _latestVersion.SetBounds(160, 64, 300, 28);
        _installedVersion.Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold);
        _latestVersion.Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold);
        card.Controls.Add(_installedVersion);
        card.Controls.Add(_latestVersion);

        _status.SetBounds(30, 250, 480, 38);
        _status.ForeColor = Color.FromArgb(198, 200, 207);
        _status.Text = "Comprobando actualizaciones…";
        _status.AutoEllipsis = true;

        _progressBar.SetBounds(30, 290, 480, 12);
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Visible = false;

        _primaryButton.SetBounds(28, 320, 220, 40);
        StyleButton(_primaryButton, primary: true);
        _primaryButton.Text = "Comprobando…";
        _primaryButton.Click += PrimaryButton_Click;

        _openButton.SetBounds(258, 320, 135, 40);
        StyleButton(_openButton, primary: false);
        _openButton.Text = "Abrir instalada";
        _openButton.Click += (_, _) => LaunchInstalled();

        _checkButton.SetBounds(403, 320, 113, 40);
        StyleButton(_checkButton, primary: false);
        _checkButton.Text = "Buscar";
        _checkButton.Click += async (_, _) => await CheckForUpdatesAsync(showProgress: true);

        _releaseLink.SetBounds(31, 369, 400, 22);
        _releaseLink.Text = "Ver notas y versiones en GitHub";
        _releaseLink.LinkColor = Color.FromArgb(177, 166, 255);
        _releaseLink.ActiveLinkColor = Color.FromArgb(208, 199, 255);
        _releaseLink.LinkClicked += (_, _) => OpenUrl(_release?.PageUrl ?? GitHubReleaseClient.ReleasesPage);

        Controls.AddRange(new Control[]
        {
            title, subtitle, card, _status, _progressBar, _primaryButton, _openButton, _checkButton, _releaseLink
        });
        Load += async (_, _) =>
        {
            _installed = _installer.FindInstalled();
            UpdateVersionLabels();
            await CheckForUpdatesAsync(showProgress: false);
        };
        FormClosing += (_, _) => _lifetime.Cancel();
    }

    private static Label MakeCaption(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = Color.FromArgb(165, 169, 180),
        Font = new Font("Segoe UI", 9, FontStyle.Bold)
    };

    private static void StyleButton(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = primary ? Color.FromArgb(255, 195, 86) : Color.FromArgb(71, 76, 90);
        button.BackColor = primary ? Color.FromArgb(255, 195, 86) : Color.FromArgb(42, 45, 54);
        button.ForeColor = primary ? Color.FromArgb(34, 30, 22) : Color.FromArgb(237, 233, 226);
        button.Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
    }

    private async Task CheckForUpdatesAsync(bool showProgress)
    {
        if (_busy) return;
        _busy = true;
        _checked = false;
        _status.Text = showProgress ? "Consultando GitHub Releases…" : "Comprobando la versión más reciente…";
        _releaseLink.Enabled = false;
        UpdateButtons();
        try
        {
            _release = await _releaseClient.GetLatestAsync(_lifetime.Token);
            _checked = true;
            _installed = _installer.FindInstalled();
            UpdateVersionLabels();
            if (_installed is null)
                _status.Text = $"Versión {_release.Version} disponible. Se instalará en tu perfil de Windows.";
            else if (_release.Version > _installed.Version)
                _status.Text = $"Hay una actualización disponible: {_installed.Version} → {_release.Version}.";
            else
                _status.Text = "Tienes la versión más reciente instalada.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _release = null;
            _status.Text = _installed is null
                ? "No se pudo consultar la release. Revisa tu conexión a Internet."
                : "No se pudo comprobar si hay actualizaciones. Puedes abrir la versión instalada.";
            _latestVersion.Text = "No disponible";
            _latestVersion.ForeColor = Color.FromArgb(194, 139, 139);
            _releaseLink.Enabled = true;
            _ = ex;
        }
        finally
        {
            _busy = false;
            _releaseLink.Enabled = true;
            UpdateButtons();
        }
    }

    private async void PrimaryButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        if (!_checked || _release is null)
        {
            await CheckForUpdatesAsync(showProgress: true);
            if (!_checked || _release is null)
            {
                if (_installed is not null) LaunchInstalled();
                return;
            }
        }
        if (_installed is not null && _installed.Version >= _release.Version)
        {
            LaunchInstalled();
            return;
        }

        _busy = true;
        _progressBar.Visible = true;
        _progressBar.Value = 0;
        UpdateButtons();
        try
        {
            var progress = new Progress<InstallProgress>(p =>
            {
                _status.Text = p.Message;
                _progressBar.Value = Math.Clamp(p.Percent, 0, 100);
            });
            _installed = await _installer.InstallAsync(_release, progress, _lifetime.Token);
            UpdateVersionLabels();
            _status.Text = "Instalación lista. Abriendo Cortador3D Studio…";
            LaunchInstalled();
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Instalación cancelada. La versión anterior se conserva.";
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo instalar: " + ex.Message;
        }
        finally
        {
            _busy = false;
            _progressBar.Visible = false;
            UpdateButtons();
        }
    }

    private void LaunchInstalled()
    {
        if (_installed is null || !File.Exists(_installed.ExecutablePath))
        {
            _status.Text = "No hay una instalación válida. Pulsa «Descargar e instalar».";
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(_installed.ExecutablePath)
            {
                WorkingDirectory = _installed.DirectoryPath,
                UseShellExecute = true
            });
            Close();
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo abrir la aplicación: " + ex.Message;
        }
    }

    private void UpdateVersionLabels()
    {
        _installedVersion.Text = _installed is null ? "No instalada" : _installed.Version.ToString();
        _installedVersion.ForeColor = _installed is null ? Color.FromArgb(194, 139, 139) : Color.FromArgb(237, 233, 226);
        _latestVersion.Text = _release is null ? "Comprobando…" : _release.Version.ToString();
        _latestVersion.ForeColor = _release is null ? Color.FromArgb(178, 181, 190) : Color.FromArgb(157, 211, 166);
    }

    private void UpdateButtons()
    {
        _primaryButton.Enabled = !_busy && (_release is not null || _installed is not null);
        if (_installed is null)
            _primaryButton.Text = _busy ? "Procesando…" : "Descargar e instalar";
        else if (_release is not null && _release.Version > _installed.Version)
            _primaryButton.Text = _busy ? "Actualizando…" : "Actualizar y abrir";
        else
            _primaryButton.Text = _busy ? "Procesando…" : "Abrir Cortador3D";

        _openButton.Enabled = !_busy && _installed is not null;
        _checkButton.Enabled = !_busy;
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }
}
