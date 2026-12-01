using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DockerAppDeployer.Models;
using Microsoft.AspNetCore.DataProtection;

namespace DockerAppDeployer.Services;

public class GitDeploymentService
{
    private readonly DeploymentService _deploymentService;
    private readonly IDataProtector _protector;
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> _projectLocks = new();

    public GitDeploymentService(
        DeploymentService deploymentService,
        IDataProtectionProvider dataProtectionProvider)
    {
        _deploymentService = deploymentService;
        _protector = dataProtectionProvider.CreateProtector("DockerAppDeployer.GitCredentials.v1");
    }

    public string ProtectToken(string plainToken) => _protector.Protect(plainToken);

    public string UnprotectToken(string encryptedToken) => _protector.Unprotect(encryptedToken);

    public string GenerateWebhookToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public SemaphoreSlim GetProjectLock(int projectId) =>
        _projectLocks.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));

    // Depoyu klonlar veya günceller, .env yazar ve docker compose up -d --build çalıştırır
    public async Task<(bool Success, string Output, string WorkingDirectory)> CloneAndDeployAsync(
        DeployedProject project,
        string? envContent = null)
    {
        if (string.IsNullOrWhiteSpace(project.GitRepoUrl))
            return (false, "Git depo adresi tanımlı değil.", project.DirectoryPath);

        var safeProjectDir = _deploymentService.GetSafeProjectDirectory(project.ProjectSlug);
        var repoDir = Path.Combine(safeProjectDir, "repo");

        // 1. Klonlama veya mevcut depoyu sıfırlayıp çekme
        var gitResult = await SyncRepositoryAsync(project, safeProjectDir, repoDir);
        if (!gitResult.Success)
            return (false, $"Git Hatası:\n{gitResult.Output}", safeProjectDir);

        // 2. Compose dosyasının yolunu doğrula ve çalışma dizinini belirle
        var relativeCompose = string.IsNullOrWhiteSpace(project.ComposeFilePath)
            ? "docker-compose.yaml"
            : project.ComposeFilePath.Trim().TrimStart('/', '\\');

        var fullComposePath = Path.GetFullPath(Path.Combine(repoDir, relativeCompose));
        var repoRootWithSlash = Path.GetFullPath(repoDir).TrimEnd(Path.DirectorySeparatorChar)
                                + Path.DirectorySeparatorChar;

        if (!fullComposePath.StartsWith(repoRootWithSlash, StringComparison.Ordinal))
            return (false, "Güvenlik ihlali: Compose dosya yolu depo dizini dışına çıkamaz.", repoDir);

        if (!File.Exists(fullComposePath))
        {
            // Kullanıcı varsayılan bıraktıysa .yml alternatifini kontrol et
            if (relativeCompose == "docker-compose.yaml" &&
                File.Exists(Path.Combine(repoDir, "docker-compose.yml")))
            {
                fullComposePath = Path.Combine(repoDir, "docker-compose.yml");
            }
            else
            {
                return (false, $"Belirtilen compose dosyası bulunamadı: {relativeCompose}", repoDir);
            }
        }

        var workingDir = Path.GetDirectoryName(fullComposePath)!;
        var composeFileName = Path.GetFileName(fullComposePath);

        // 3. Kullanıcı .env içeriği girdiyse çalışma dizinine yaz
        if (envContent != null)
        {
            var envFilePath = Path.Combine(workingDir, ".env");
            if (string.IsNullOrWhiteSpace(envContent))
            {
                if (File.Exists(envFilePath))
                    File.Delete(envFilePath);
            }
            else
            {
                await File.WriteAllTextAsync(envFilePath, envContent.Replace("\r\n", "\n"), Encoding.UTF8);
            }
        }

        // 4. Docker Compose ile build al ve başlat
        var (composeSuccess, composeOutput) = await _deploymentService.RunComposeCommandAsync(
            workingDir,
            project.ProjectSlug,
            $"-f \"{composeFileName}\" up -d --build --remove-orphans");

        return (composeSuccess, composeOutput, workingDir);
    }

    private async Task<(bool Success, string Output)> SyncRepositoryAsync(
        DeployedProject project,
        string safeProjectDir,
        string repoDir)
    {
        Directory.CreateDirectory(safeProjectDir);

        var branchOrRef = string.IsNullOrWhiteSpace(project.GitReference)
            ? "main"
            : project.GitReference.Trim();

        // Önceki klon farklı bir URL'ye aitse temizle
        if (Directory.Exists(Path.Combine(repoDir, ".git")))
        {
            var (remoteOk, currentRemote) = await RunGitCommandAsync(repoDir, "remote get-url origin", project);
            if (!remoteOk || !currentRemote.Trim().Equals(project.GitRepoUrl!.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(repoDir, recursive: true);
            }
        }
        else if (Directory.Exists(repoDir))
        {
            Directory.Delete(repoDir, recursive: true);
        }

        if (!Directory.Exists(Path.Combine(repoDir, ".git")))
        {
            var cloneArgs = $"clone --depth 1 --branch \"{branchOrRef}\" \"{project.GitRepoUrl!.Trim()}\" \"{repoDir}\"";
            var cloneRes = await RunGitCommandAsync(safeProjectDir, cloneArgs, project);
            if (!cloneRes.Success)
            {
                // Eğer kullanıcı spesifik bir commit SHA veya tag verdiyse normal clone + checkout dene
                if (Directory.Exists(repoDir))
                    Directory.Delete(repoDir, recursive: true);

                var fullClone = await RunGitCommandAsync(safeProjectDir, $"clone \"{project.GitRepoUrl!.Trim()}\" \"{repoDir}\"", project);
                if (!fullClone.Success)
                    return fullClone;

                return await RunGitCommandAsync(repoDir, $"checkout \"{branchOrRef}\"", project);
            }

            return cloneRes;
        }
        else
        {
            // Mevcut depoda temiz fetch + reset yap (yerel değişiklik çakışmalarını önler)
            var fetchRes = await RunGitCommandAsync(repoDir, $"fetch --depth 1 origin \"{branchOrRef}\"", project);
            if (!fetchRes.Success)
            {
                // Commit SHA ise tüm origin'i fetch et
                fetchRes = await RunGitCommandAsync(repoDir, "fetch origin", project);
                if (!fetchRes.Success)
                    return fetchRes;
            }

            var checkoutRes = await RunGitCommandAsync(repoDir, $"checkout -f \"{branchOrRef}\"", project);
            if (!checkoutRes.Success)
            {
                return await RunGitCommandAsync(repoDir, "reset --hard FETCH_HEAD", project);
            }

            return await RunGitCommandAsync(repoDir, "reset --hard FETCH_HEAD", project);
        }
    }

    private async Task<(bool Success, string Output)> RunGitCommandAsync(
        string workingDirectory,
        string arguments,
        DeployedProject project)
    {
        string? askPassScriptPath = null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            // Etkileşimli şifre sorma ekranını kapat
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

            if (project.IsPrivateRepo &&
                !string.IsNullOrWhiteSpace(project.GitUsername) &&
                !string.IsNullOrWhiteSpace(project.EncryptedGitToken))
            {
                var plainToken = UnprotectToken(project.EncryptedGitToken);

                // Şifreyi komuta veya .git/config'e yazmadan geçici GIT_ASKPASS betiği ile ver
                askPassScriptPath = Path.Combine(Path.GetTempPath(), $"git_askpass_{Guid.NewGuid():N}.sh");
                var scriptContent = "#!/bin/sh\n" +
                                    "case \"$1\" in\n" +
                                    "  *Username*) printf '%s\\n' \"$DEPLOYER_GIT_USER\" ;;\n" +
                                    "  *Password*) printf '%s\\n' \"$DEPLOYER_GIT_TOKEN\" ;;\n" +
                                    "esac\n";

                await File.WriteAllTextAsync(askPassScriptPath, scriptContent);
                File.SetUnixFileMode(askPassScriptPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

                psi.Environment["GIT_ASKPASS"] = askPassScriptPath;
                psi.Environment["DEPLOYER_GIT_USER"] = project.GitUsername.Trim();
                psi.Environment["DEPLOYER_GIT_TOKEN"] = plainToken;
            }

            using var process = new Process { StartInfo = psi };
            process.Start();

            var stdOutTask = process.StandardOutput.ReadToEndAsync();
            var stdErrTask = process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync();

            var combined = ((await stdOutTask) + "\n" + (await stdErrTask)).Trim();
            return (process.ExitCode == 0, combined);
        }
        finally
        {
            if (askPassScriptPath != null && File.Exists(askPassScriptPath))
            {
                try { File.Delete(askPassScriptPath); } catch { }
            }
        }
    }
}