using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Pulvez.Desktop;

public sealed class MainForm : Form
{
    private readonly BackendProcessHost _backend = new();
    private readonly CancellationTokenSource _startupCancellation = new();
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new()
    {
        Dock = DockStyle.Bottom,
        Height = 32,
        Text = "Iniciando o Pulvez...",
        TextAlign = ContentAlignment.MiddleCenter,
    };
    private bool _shutdownStarted;
    private bool _allowClose;
    private Uri? _applicationUri;

    public MainForm()
    {
        Text = "Pulvez";
        Width = 1280;
        Height = 800;
        MinimumSize = new Size(800, 600);
        Controls.Add(_webView);
        Controls.Add(_status);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);

        try
        {
            await _webView.EnsureCoreWebView2Async();
            _startupCancellation.Token.ThrowIfCancellationRequested();
            _webView.CoreWebView2.Settings.IsWebMessageEnabled = true;
            _webView.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            _webView.CoreWebView2.NavigationStarting += OnNavigationStarting;

            _status.Text = "Iniciando o serviço local...";
            _applicationUri = await _backend.StartAsync(_startupCancellation.Token);
            _webView.Source = _applicationUri;
            _status.Visible = false;
        }
        catch (OperationCanceledException) when (_startupCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"Não foi possível iniciar o Pulvez.{Environment.NewLine}" +
                $"Verifique se o WebView2 Runtime e o backend estão disponíveis.{Environment.NewLine}{Environment.NewLine}" +
                exception.Message,
                "Falha ao iniciar",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsLocalApplicationOrigin(e.Uri))
        {
            e.Cancel = true;
        }
    }

    private async void OnWebMessageReceived(
        object? sender,
        CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsLocalApplicationOrigin(e.Source))
        {
            return;
        }

        string? requestId;
        string? command;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            var root = message.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            command = root.TryGetProperty("type", out var typeElement) &&
                typeElement.ValueKind == JsonValueKind.String
                ? typeElement.GetString()
                : null;
            requestId = root.TryGetProperty("requestId", out var requestElement) &&
                requestElement.ValueKind == JsonValueKind.String
                ? requestElement.GetString()
                : null;
        }
        catch (JsonException)
        {
            return;
        }

        if (!Guid.TryParse(requestId, out _) ||
            command is not ("select-folder" or "select-files"))
        {
            return;
        }

        try
        {
            DesktopImageSelection? selection = command switch
            {
                "select-folder" => await SelectFolderAsync(),
                "select-files" => await SelectFilesAsync(),
                _ => null,
            };

            _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "selection-result",
                requestId,
                selectionId = selection?.SelectionId,
                fileNames = selection?.FileNames ?? [],
            }));
        }
        catch (Exception)
        {
            _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "selection-result",
                requestId,
                error = "Não foi possível registrar a seleção. Verifique o acesso aos arquivos e tente novamente.",
            }));
        }
    }

    private async Task<DesktopImageSelection?> SelectFolderAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Selecione a pasta com as fotografias do drone.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return null;
        }

        return await _backend.RegisterImageSelectionAsync(
            dialog.SelectedPath,
            filePaths: null,
            CancellationToken.None);
    }

    private async Task<DesktopImageSelection?> SelectFilesAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Selecione as fotografias do drone",
            Filter = "Fotografias JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg",
            Multiselect = true,
            CheckFileExists = true,
            CheckPathExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return null;
        }

        return await _backend.RegisterImageSelectionAsync(
            directoryPath: null,
            dialog.FileNames,
            CancellationToken.None);
    }

    private bool IsLocalApplicationOrigin(string value)
    {
        return _applicationUri is not null &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, _applicationUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(uri.Host, _applicationUri.Host, StringComparison.OrdinalIgnoreCase) &&
            uri.Port == _applicationUri.Port;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            if (!_shutdownStarted)
            {
                _shutdownStarted = true;
                Enabled = false;
                _ = ShutdownAsync();
            }

            return;
        }

        base.OnFormClosing(e);
    }

    private async Task ShutdownAsync()
    {
        _startupCancellation.Cancel();
        try
        {
            await _backend.DisposeAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"Não foi possível encerrar o serviço local corretamente.{Environment.NewLine}{exception.Message}",
                "Falha ao encerrar",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _startupCancellation.Dispose();
            _allowClose = true;
            Close();
        }
    }
}
