using System.Diagnostics;

// Корневой лаунчер для команды `dotnet run` из корня репозитория.
// Собирает Wms.Web (через ProjectReference) и запускает его отдельным процессом,
// чтобы веб-приложение работало со своим content root (src/Wms.Web).

var baseDir = new DirectoryInfo(
    AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
var configuration = baseDir.Parent?.Name ?? "Debug";

string? webProjectDir = null;
for (var probe = baseDir; probe is not null; probe = probe.Parent)
{
    var candidate = Path.Combine(probe.FullName, "src", "Wms.Web");
    if (File.Exists(Path.Combine(candidate, "Wms.Web.csproj")))
    {
        webProjectDir = candidate;
        break;
    }
}

string workDir;
string webDll;
if (webProjectDir is not null)
{
    workDir = webProjectDir;
    webDll = Path.Combine(webProjectDir, "bin", configuration, "net8.0", "Wms.Web.dll");
    if (!File.Exists(webDll))
        webDll = Path.Combine(webProjectDir, "bin", "Debug", "net8.0", "Wms.Web.dll");
}
else
{
    workDir = AppContext.BaseDirectory;
    webDll = Path.Combine(AppContext.BaseDirectory, "Wms.Web.dll");
}

if (!File.Exists(webDll))
{
    Console.Error.WriteLine("Не найден скомпилированный Wms.Web.dll. Выполните: dotnet build");
    return 1;
}

var dotnet = ResolveDotnet();

static string ResolveDotnet()
{
    var fromHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
    if (!string.IsNullOrWhiteSpace(fromHost) && File.Exists(fromHost))
        return fromHost;

    var exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var candidates = new[]
    {
        Path.Combine(home, ".dotnet", exeName),
        "/usr/share/dotnet/dotnet",
        "/usr/lib/dotnet/dotnet",
        "/opt/dotnet/dotnet"
    };

    foreach (var candidate in candidates)
    {
        if (File.Exists(candidate))
            return candidate;
    }

    return "dotnet";
}

var psi = new ProcessStartInfo(dotnet)
{
    WorkingDirectory = workDir,
    UseShellExecute = false
};
psi.ArgumentList.Add(webDll);
foreach (var arg in args)
    psi.ArgumentList.Add(arg);

using var process = Process.Start(psi)
                    ?? throw new InvalidOperationException("Не удалось запустить процесс Wms.Web.");

Console.CancelKeyPress += (_, e) =>
{
    // Даём дочернему процессу завершиться штатно по SIGINT, а сами ждём его выхода.
    e.Cancel = true;
};

process.WaitForExit();
return process.ExitCode;
