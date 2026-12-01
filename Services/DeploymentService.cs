using DockerAppDeployer.Models;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DockerAppDeployer.Services;

public class DeploymentService
{
    private readonly string _deploymentsRoot;

    public DeploymentService(IConfiguration configuration)
    {
        var root = configuration["DEPLOYMENTS_ROOT_PATH"]
            ?? throw new InvalidOperationException("DEPLOYMENTS_ROOT_PATH tanımlı değil.");

        _deploymentsRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
    }

    public string GenerateSlug(string projectName)
    {
        var slug = projectName.ToLowerInvariant()
            .Replace("ı", "i").Replace("ğ", "g").Replace("ü", "u")
            .Replace("ş", "s").Replace("ö", "o").Replace("ç", "c");

        slug = Regex.Replace(slug, @"[^a-z0-9\-]", "-");
        slug = Regex.Replace(slug, @"-+", "-").Trim('-');

        return string.IsNullOrWhiteSpace(slug) ? $"app-{Guid.NewGuid():N}"[..12] : slug;
    }

    public string GetSafeProjectDirectory(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || slug.Contains(".."))
            throw new UnauthorizedAccessException("Geçersiz proje dizini.");

        var fullPath = Path.GetFullPath(Path.Combine(_deploymentsRoot, slug));

        if (!fullPath.StartsWith(_deploymentsRoot, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Yetkisiz dizin erişimi engellendi.");

        return fullPath;
    }

    public async Task<string> ExtractZipSafelyAsync(IFormFile zipFile, string projectDirectory)
    {
        if (Directory.Exists(projectDirectory))
            Directory.Delete(projectDirectory, recursive: true);

        Directory.CreateDirectory(projectDirectory);

        var tempZipPath = Path.Combine(projectDirectory, "_upload.zip");
        await using (var stream = new FileStream(tempZipPath, FileMode.Create))
        {
            await zipFile.CopyToAsync(stream);
        }

        try
        {
            var destRootWithSlash = Path.GetFullPath(projectDirectory).TrimEnd(Path.DirectorySeparatorChar)
                                    + Path.DirectorySeparatorChar;

            using var archive = ZipFile.OpenRead(tempZipPath);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                    continue;

                var destinationPath = Path.GetFullPath(Path.Combine(projectDirectory, entry.FullName));

                if (!destinationPath.StartsWith(destRootWithSlash, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException($"Güvenlik ihlali: Zip içinde geçersiz dosya yolu ({entry.FullName}).");

                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(destinationPath);
                }
                else
                {
                    var parentDir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(parentDir))
                        Directory.CreateDirectory(parentDir);

                    entry.ExtractToFile(destinationPath, overwrite: true);
                }
            }
        }
        finally
        {
            if (File.Exists(tempZipPath))
                File.Delete(tempZipPath);
        }

        return ResolveComposeWorkingDirectory(projectDirectory);
    }

    private static string ResolveComposeWorkingDirectory(string rootDir)
    {
        if (HasComposeFile(rootDir))
            return rootDir;

        var subDirs = Directory.GetDirectories(rootDir);
        if (subDirs.Length == 1 && HasComposeFile(subDirs[0]))
            return subDirs[0];

        throw new FileNotFoundException("Zip paketi içerisinde 'docker-compose.yaml' veya 'docker-compose.yml' dosyası bulunamadı.");
    }

    private static bool HasComposeFile(string dir) =>
        File.Exists(Path.Combine(dir, "docker-compose.yaml")) ||
        File.Exists(Path.Combine(dir, "docker-compose.yml"));

    public async Task<(bool Success, string Output)> RunComposeCommandAsync(
        string workingDirectory, string projectSlug, string arguments)
    {
        var safeDir = Path.GetFullPath(workingDirectory);
        if (!safeDir.StartsWith(_deploymentsRoot, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Yetkisiz çalışma dizini.");

        var composeProjectName = $"deployer_{projectSlug}";
        var fullArgs = $"compose -p {composeProjectName} {arguments}";

        var psi = new ProcessStartInfo
        {
            FileName = "docker",
            Arguments = fullArgs,
            WorkingDirectory = safeDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdOutTask = process.StandardOutput.ReadToEndAsync();
        var stdErrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync();

        var output = (await stdOutTask) + "\n" + (await stdErrTask);
        return (process.ExitCode == 0, output.Trim());
    }

    // Projeye ait container'ların canlı durumunu getirir
    public async Task<List<ContainerStatusInfo>> GetProjectContainersAsync(string workingDirectory, string projectSlug)
    {
        var result = new List<ContainerStatusInfo>();
        if (!Directory.Exists(workingDirectory))
            return result;

        var (success, output) = await RunComposeCommandAsync(workingDirectory, projectSlug, "ps -a --format json");
        if (!success || string.IsNullOrWhiteSpace(output))
            return result;

        // Docker Compose v2 her container için ayrı bir JSON satırı (NDJSON) döner
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (!line.StartsWith('{')) continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                result.Add(new ContainerStatusInfo
                {
                    Name = root.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "",
                    Service = root.TryGetProperty("Service", out var s) ? s.GetString() ?? "" : "",
                    State = root.TryGetProperty("State", out var st) ? st.GetString() ?? "" : "",
                    Status = root.TryGetProperty("Status", out var stu) ? stu.GetString() ?? "" : "",
                    Ports = root.TryGetProperty("Ports", out var p) ? p.GetString() ?? "" : ""
                });
            }
            catch
            {
                // JSON dışı uyarı satırlarını yoksay
            }
        }

        return result;
    }

    // Container loglarını getirir (İsteğe bağlı servis filtresi ile)
    public async Task<string> GetProjectLogsAsync(string workingDirectory, string projectSlug, string? serviceName = null, int tail = 200)
    {
        if (!Directory.Exists(workingDirectory))
            return "Proje dizini bulunamadı.";

        var serviceArg = string.IsNullOrWhiteSpace(serviceName)
            ? ""
            : Regex.Replace(serviceName, @"[^a-zA-Z0-9_\-\.]", "");

        var (_, output) = await RunComposeCommandAsync(
            workingDirectory,
            projectSlug,
            $"logs --no-color --tail={tail} {serviceArg}".Trim());

        return string.IsNullOrWhiteSpace(output) ? "Henüz log kaydı bulunmuyor." : output;
    }

    // Proje klasörünü yalnızca DEPLOYMENTS_ROOT_PATH içindeyse güvenle siler
    public void DeleteProjectDirectorySafely(string slug)
    {
        var safeDir = GetSafeProjectDirectory(slug);
        if (Directory.Exists(safeDir))
            Directory.Delete(safeDir, recursive: true);
    }
}