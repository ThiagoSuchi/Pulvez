using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Pulvez.Desktop;

internal sealed class BackendProcessHost : IAsyncDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private readonly TaskCompletionSource<Uri> _listeningUri =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _processExited =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<string> _recentOutput = new();
    private readonly object _outputLock = new();
    private Process? _process;
    private string? _desktopBridgeToken;
    private Uri? _applicationUri;

    public async Task<Uri> StartAsync(CancellationToken cancellationToken)
    {
        if (_process is not null)
        {
            throw new InvalidOperationException("O serviço local já foi iniciado.");
        }

        var launch = ResolveBackend();
        var startInfo = new ProcessStartInfo
        {
            FileName = launch.FileName,
            WorkingDirectory = launch.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (launch.UsePerUserDataDirectory)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                throw new InvalidOperationException("A pasta LocalAppData do usuário não está disponível.");
            }

            _desktopBridgeToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            startInfo.Environment["DesktopBridge__Token"] = _desktopBridgeToken;

            var userDataDirectory = Path.Combine(localAppData, "Pulvez");
            Directory.CreateDirectory(userDataDirectory);
            startInfo.Environment["ConnectionStrings__DefaultConnection"] =
                $"Data Source={Path.Combine(userDataDirectory, "agrovision.db")}";
        }

        foreach (var argument in launch.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add("http://127.0.0.1:0");
        startInfo.Environment["DOTNET_NOLOGO"] = "1";

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.OutputDataReceived += OnOutput;
        _process.ErrorDataReceived += OnOutput;
        _process.Exited += (_, _) => _processExited.TrySetResult();

        if (!_process.Start())
        {
            throw new InvalidOperationException("O processo do backend não pôde ser iniciado.");
        }

        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var timeout = Task.Delay(StartupTimeout, cancellationToken);
        var startup = await Task.WhenAny(_listeningUri.Task, _processExited.Task, timeout);
        cancellationToken.ThrowIfCancellationRequested();

        if (startup == _processExited.Task)
        {
            throw new InvalidOperationException(
                $"O backend encerrou durante a inicialização.{Environment.NewLine}{GetRecentOutput()}");
        }

        if (startup == timeout)
        {
            throw new TimeoutException(
                $"O backend não abriu uma porta dentro de {StartupTimeout.TotalSeconds:0} segundos." +
                $"{Environment.NewLine}{GetRecentOutput()}");
        }

        var applicationUri = await _listeningUri.Task;
        await WaitForHealthAsync(applicationUri, cancellationToken);
        _applicationUri = applicationUri;
        return applicationUri;
    }

    public async Task<DesktopImageSelection> RegisterImageSelectionAsync(
        string? directoryPath,
        IReadOnlyList<string>? filePaths,
        CancellationToken cancellationToken)
    {
        if (_applicationUri is null || _desktopBridgeToken is null)
        {
            throw new InvalidOperationException("O backend local ainda não está disponível.");
        }

        using var client = new HttpClient { BaseAddress = _applicationUri };
        client.DefaultRequestHeaders.Add("X-Pulvez-Desktop-Token", _desktopBridgeToken);
        var response = await client.PostAsJsonAsync(
            "/api/desktop/image-selections",
            new DesktopImageSelectionRequest(directoryPath, filePaths),
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                response.StatusCode == System.Net.HttpStatusCode.BadRequest
                    ? "A seleção não pôde ser validada pelo backend."
                    : $"Não foi possível registrar a seleção (HTTP {(int)response.StatusCode}).");
        }

        return await response.Content.ReadFromJsonAsync<DesktopImageSelection>(
                   cancellationToken: cancellationToken)
               ?? throw new InvalidOperationException("O backend retornou uma seleção inválida.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is not { HasExited: false } process)
        {
            _process?.Dispose();
            _process = null;
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        finally
        {
            process.Dispose();
            _process = null;
        }
    }

    private void OnOutput(object sender, DataReceivedEventArgs eventArgs)
    {
        if (eventArgs.Data is not { } line)
        {
            return;
        }

        lock (_outputLock)
        {
            _recentOutput.Enqueue(line);
            while (_recentOutput.Count > 20)
            {
                _recentOutput.Dequeue();
            }
        }

        var match = Regex.Match(line, @"Now listening on:\s+(https?://127\.0\.0\.1:\d+)");
        if (match.Success && Uri.TryCreate(match.Groups[1].Value, UriKind.Absolute, out var uri))
        {
            _listeningUri.TrySetResult(uri);
        }
    }

    private async Task WaitForHealthAsync(Uri applicationUri, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var healthUri = new Uri(applicationUri, "/api/health");
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < StartupTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process is not { HasExited: false })
            {
                throw new InvalidOperationException(
                    $"O backend encerrou antes de ficar disponível.{Environment.NewLine}{GetRecentOutput()}");
            }

            HttpResponseMessage? response = null;
            try
            {
                response = await client.GetAsync(healthUri, cancellationToken);
            }
            catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(250, cancellationToken);
            }

            if (response is null)
            {
                continue;
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"O endpoint de saúde do backend respondeu HTTP {(int)response.StatusCode}.");
                }
            }

            return;
        }

        throw new TimeoutException(
            $"O backend iniciou, mas não respondeu ao endpoint de saúde em {StartupTimeout.TotalSeconds:0} segundos.");
    }

    private string GetRecentOutput()
    {
        lock (_outputLock)
        {
            return string.Join(Environment.NewLine, _recentOutput);
        }
    }

    private static BackendLaunch ResolveBackend()
    {
        var bundledDirectory = Path.Combine(AppContext.BaseDirectory, "backend");
        var bundledExecutable = Path.Combine(bundledDirectory, "Pulvez.Api.exe");
        if (File.Exists(bundledExecutable))
        {
            return new BackendLaunch(bundledExecutable, [], bundledDirectory, UsePerUserDataDirectory: true);
        }

        var bundledAssembly = Path.Combine(bundledDirectory, "Pulvez.Api.dll");
        if (File.Exists(bundledAssembly))
        {
            return new BackendLaunch("dotnet", [bundledAssembly], bundledDirectory, UsePerUserDataDirectory: true);
        }

        var repositoryRoot = FindRepositoryRoot(AppContext.BaseDirectory);
        if (repositoryRoot is not null)
        {
            var apiDirectory = Path.Combine(repositoryRoot, "backend", "src", "Pulvez.Api");
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                var assembly = Path.Combine(apiDirectory, "bin", configuration, "net10.0", "Pulvez.Api.dll");
                if (File.Exists(assembly))
                {
                    return new BackendLaunch("dotnet", [assembly], apiDirectory, UsePerUserDataDirectory: false);
                }
            }
        }

        throw new FileNotFoundException(
            "Backend do Pulvez não encontrado. Coloque Pulvez.Api.exe ou Pulvez.Api.dll na pasta backend ao lado do aplicativo.");
    }

    private static string? FindRepositoryRoot(string startDirectory)
    {
        for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "backend", "src", "Pulvez.Api", "Pulvez.Api.csproj")))
            {
                return directory.FullName;
            }
        }

        return null;
    }

    private sealed record BackendLaunch(
        string FileName,
        string[] Arguments,
        string WorkingDirectory,
        bool UsePerUserDataDirectory);

    private sealed record DesktopImageSelectionRequest(
        string? DirectoryPath,
        IReadOnlyList<string>? FilePaths);
}

internal sealed record DesktopImageSelection(Guid SelectionId, IReadOnlyList<string> FileNames);
