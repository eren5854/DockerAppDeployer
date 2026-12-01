using DockerAppDeployer.Context;
using DockerAppDeployer.Models;
using DockerAppDeployer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AppDeployer.Controllers;

[Authorize]
public class HomeController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly DeploymentService _deploymentService;
    private readonly GitDeploymentService _gitDeploymentService;

    public HomeController(
        ApplicationDbContext db,
        DeploymentService deploymentService,
        GitDeploymentService gitDeploymentService)
    {
        _db = db;
        _deploymentService = deploymentService;
        _gitDeploymentService = gitDeploymentService;
    }

    // 1. Ana Sayfa: Canlı Durumlarıyla Birlikte Uygulama Listesi
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var query = _db.DeployedProjects.OrderByDescending(p => p.UpdatedAt);
        var projects = await EntityFrameworkQueryableExtensions.ToListAsync(query);

        var viewModel = new List<ProjectListItemViewModel>();

        foreach (var project in projects)
        {
            var containers = await _deploymentService.GetProjectContainersAsync(project.DirectoryPath, project.ProjectSlug);
            var total = containers.Count;
            var running = containers.Count(c => c.State.Equals("running", StringComparison.OrdinalIgnoreCase));

            string summaryState;
            if (!string.IsNullOrEmpty(project.LastErrorMessage) && running == 0)
                summaryState = "Hata";
            else if (total > 0 && running == total)
                summaryState = "Çalışıyor";
            else if (running > 0 && running < total)
                summaryState = "Kısmi Çalışıyor";
            else
                summaryState = "Durduruldu";

            viewModel.Add(new ProjectListItemViewModel
            {
                Project = project,
                TotalContainers = total,
                RunningContainers = running,
                SummaryState = summaryState
            });
        }

        return View(viewModel);
    }

    // 2. Yeni Uygulama Ekleme Sayfası (GET)
    [HttpGet]
    public IActionResult Create()
    {
        return View();
    }

    // 2A. Yeni Uygulama Ekleme ve Canlıya Alma - ZIP (POST) [MEVCUT SİSTEM KORUNDU]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string projectName, IFormFile? zipFile)
    {
        if (string.IsNullOrWhiteSpace(projectName))
        {
            TempData["Error"] = "Uygulama adı boş bırakılamaz.";
            return View();
        }

        if (zipFile == null || zipFile.Length == 0 ||
            !Path.GetExtension(zipFile.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = "Lütfen geçerli bir .zip dosyası seçin.";
            return View();
        }

        var slug = _deploymentService.GenerateSlug(projectName);

        var exists = await EntityFrameworkQueryableExtensions
            .AnyAsync(_db.DeployedProjects, p => p.ProjectSlug == slug);

        if (exists)
        {
            TempData["Error"] = $"'{slug}' kod adına sahip bir uygulama zaten mevcut. Farklı bir isim verin veya mevcut uygulamayı güncelleyin.";
            return View();
        }

        var safeProjectDir = _deploymentService.GetSafeProjectDirectory(slug);

        var project = new DeployedProject
        {
            Name = projectName.Trim(),
            ProjectSlug = slug,
            DirectoryPath = safeProjectDir,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        try
        {
            var workingDir = await _deploymentService.ExtractZipSafelyAsync(zipFile, safeProjectDir);
            project.DirectoryPath = workingDir;

            var (success, output) = await _deploymentService.RunComposeCommandAsync(
                workingDir, slug, "up -d --build");

            if (!success)
            {
                project.LastErrorMessage = output;
                TempData["Error"] = "Uygulama çıkarıldı ancak Docker Compose başlatılırken hata oluştu.";
            }
            else
            {
                TempData["Success"] = $"'{project.Name}' başarıyla canlıya alındı.";
            }

            _db.DeployedProjects.Add(project);
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Details), new { id = project.Id });
        }
        catch (Exception ex)
        {
            _deploymentService.DeleteProjectDirectorySafely(slug);
            TempData["Error"] = $"Yükleme başarısız: {ex.Message}";
            return View();
        }
    }

    // 2B. Yeni Uygulama Ekleme ve Canlıya Alma - GIT (POST)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateGit(
        string projectName,
        string gitRepoUrl,
        string? gitReference,
        string? composeFilePath,
        bool isPrivateRepo,
        string? gitUsername,
        string? gitToken,
        bool isWebhookEnabled,
        string? envContent,
        IFormFile? envFile)
    {
        ViewData["ActiveTab"] = "git";

        if (string.IsNullOrWhiteSpace(projectName) || string.IsNullOrWhiteSpace(gitRepoUrl))
        {
            TempData["Error"] = "Uygulama adı ve Git depo adresi zorunludur.";
            return View(nameof(Create));
        }

        if (isPrivateRepo && (string.IsNullOrWhiteSpace(gitUsername) || string.IsNullOrWhiteSpace(gitToken)))
        {
            TempData["Error"] = "Private depo seçildiğinde Kullanıcı Adı ve Access Token alanları zorunludur.";
            return View(nameof(Create));
        }

        var slug = _deploymentService.GenerateSlug(projectName);

        var exists = await EntityFrameworkQueryableExtensions
            .AnyAsync(_db.DeployedProjects, p => p.ProjectSlug == slug);

        if (exists)
        {
            TempData["Error"] = $"'{slug}' kod adına sahip bir uygulama zaten mevcut. Farklı bir isim verin.";
            return View(nameof(Create));
        }

        // Eğer kullanıcı .env dosyası yüklediyse içeriğini oku, yoksa textarea içeriğini kullan
        var finalEnvContent = await ResolveEnvContentAsync(envContent, envFile);

        var safeProjectDir = _deploymentService.GetSafeProjectDirectory(slug);

        var project = new DeployedProject
        {
            Name = projectName.Trim(),
            ProjectSlug = slug,
            DirectoryPath = safeProjectDir,
            IsGitProject = true,
            GitRepoUrl = gitRepoUrl.Trim(),
            GitReference = string.IsNullOrWhiteSpace(gitReference) ? "main" : gitReference.Trim(),
            ComposeFilePath = string.IsNullOrWhiteSpace(composeFilePath) ? "docker-compose.yaml" : composeFilePath.Trim(),
            IsPrivateRepo = isPrivateRepo,
            GitUsername = isPrivateRepo ? gitUsername?.Trim() : null,
            EncryptedGitToken = (isPrivateRepo && !string.IsNullOrWhiteSpace(gitToken))
                ? _gitDeploymentService.ProtectToken(gitToken.Trim())
                : null,
            IsWebhookEnabled = isWebhookEnabled,
            WebhookToken = isWebhookEnabled ? _gitDeploymentService.GenerateWebhookToken() : null,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        try
        {
            var (success, output, workingDir) = await _gitDeploymentService.CloneAndDeployAsync(project, finalEnvContent);
            project.DirectoryPath = workingDir;

            if (!success)
            {
                project.LastErrorMessage = output;
                TempData["Error"] = "Git projesi kaydedildi ancak çekme veya Docker Compose başlatma sırasında hata oluştu.";
            }
            else
            {
                TempData["Success"] = $"'{project.Name}' Git deposundan başarıyla canlıya alındı.";
            }

            _db.DeployedProjects.Add(project);
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Details), new { id = project.Id });
        }
        catch (Exception ex)
        {
            _deploymentService.DeleteProjectDirectorySafely(slug);
            TempData["Error"] = $"Git kurulumu başarısız: {ex.Message}";
            return View(nameof(Create));
        }
    }

    // 3. Uygulama Detay Sayfası
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);

        if (project == null)
            return NotFound();

        var containers = await _deploymentService.GetProjectContainersAsync(project.DirectoryPath, project.ProjectSlug);

        // Git projesi ise mevcut .env içeriğini detay sayfasındaki düzenleme alanına gönder
        if (project.IsGitProject && Directory.Exists(project.DirectoryPath))
        {
            var envPath = Path.Combine(project.DirectoryPath, ".env");
            if (System.IO.File.Exists(envPath))
            {
                ViewBag.CurrentEnvContent = await System.IO.File.ReadAllTextAsync(envPath);
            }
        }

        // Webhook aktifse tam URL oluştur
        if (project.IsGitProject && project.IsWebhookEnabled && !string.IsNullOrEmpty(project.WebhookToken))
        {
            ViewBag.WebhookUrl = $"{Request.Scheme}://{Request.Host}/Webhook/Trigger/{project.WebhookToken}";
        }

        var vm = new ProjectDetailsViewModel
        {
            Project = project,
            Containers = containers
        };

        return View(vm);
    }

    // Git Ayarlarını Güncelle ve Yeniden Deploy Et
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateGitSettings(
        int id,
        string gitRepoUrl,
        string? gitReference,
        string? composeFilePath,
        bool isPrivateRepo,
        string? gitUsername,
        string? gitToken,
        bool isWebhookEnabled,
        bool regenerateWebhookToken,
        string? envContent,
        IFormFile? envFile,
        bool redeployNow)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);

        if (project == null || !project.IsGitProject)
            return NotFound();

        if (string.IsNullOrWhiteSpace(gitRepoUrl))
        {
            TempData["Error"] = "Git depo adresi boş bırakılamaz.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var projectLock = _gitDeploymentService.GetProjectLock(project.Id);
        await projectLock.WaitAsync();

        try
        {
            project.GitRepoUrl = gitRepoUrl.Trim();
            project.GitReference = string.IsNullOrWhiteSpace(gitReference) ? "main" : gitReference.Trim();
            project.ComposeFilePath = string.IsNullOrWhiteSpace(composeFilePath) ? "docker-compose.yaml" : composeFilePath.Trim();
            project.IsPrivateRepo = isPrivateRepo;

            if (isPrivateRepo)
            {
                project.GitUsername = gitUsername?.Trim();
                // Yeni token girildiyse şifrele, boş bırakıldıysa mevcut şifreli token'ı koru
                if (!string.IsNullOrWhiteSpace(gitToken))
                {
                    project.EncryptedGitToken = _gitDeploymentService.ProtectToken(gitToken.Trim());
                }
            }
            else
            {
                project.GitUsername = null;
                project.EncryptedGitToken = null;
            }

            project.IsWebhookEnabled = isWebhookEnabled;
            if (isWebhookEnabled)
            {
                if (string.IsNullOrWhiteSpace(project.WebhookToken) || regenerateWebhookToken)
                {
                    project.WebhookToken = _gitDeploymentService.GenerateWebhookToken();
                }
            }
            else
            {
                project.WebhookToken = null;
            }

            var finalEnvContent = await ResolveEnvContentAsync(envContent, envFile);

            if (redeployNow)
            {
                var (success, output, workingDir) = await _gitDeploymentService.CloneAndDeployAsync(project, finalEnvContent);
                project.DirectoryPath = workingDir;
                project.LastErrorMessage = success ? null : output;

                TempData[success ? "Success" : "Error"] = success
                    ? "Git ayarları güncellendi ve uygulama yeniden canlıya alındı."
                    : "Ayarlar kaydedildi ancak yeniden başlatma sırasında hata oluştu.";
            }
            else
            {
                // Sadece .env dosyasını diskte güncelle
                if (Directory.Exists(project.DirectoryPath))
                {
                    var envPath = Path.Combine(project.DirectoryPath, ".env");
                    if (string.IsNullOrWhiteSpace(finalEnvContent))
                    {
                        if (System.IO.File.Exists(envPath)) System.IO.File.Delete(envPath);
                    }
                    else
                    {
                        await System.IO.File.WriteAllTextAsync(envPath, finalEnvContent.Replace("\r\n", "\n"));
                    }
                }

                TempData["Success"] = "Git ve Webhook ayarları güncellendi.";
            }

            project.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            project.LastErrorMessage = ex.Message;
            project.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            TempData["Error"] = $"Güncelleme hatası: {ex.Message}";
        }
        finally
        {
            projectLock.Release();
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    // Manuel Git Pull & Deploy Butonu
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncGit(int id)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);

        if (project == null || !project.IsGitProject)
            return NotFound();

        var projectLock = _gitDeploymentService.GetProjectLock(project.Id);
        await projectLock.WaitAsync();

        try
        {
            var (success, output, workingDir) = await _gitDeploymentService.CloneAndDeployAsync(project, envContent: null);
            project.DirectoryPath = workingDir;
            project.LastErrorMessage = success ? null : output;
            project.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            TempData[success ? "Success" : "Error"] = success
                ? "Git deposundan son değişiklikler çekildi ve uygulama yeniden canlıya alındı."
                : "Git senkronizasyonu veya build sırasında hata oluştu.";
        }
        finally
        {
            projectLock.Release();
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    // Başlat (docker compose up -d) [MEVCUT SİSTEM KORUNDU]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(int id)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);
        if (project == null) return NotFound();

        var composeArg = GetComposeFileArg(project);
        var (success, output) = await _deploymentService.RunComposeCommandAsync(
            project.DirectoryPath, project.ProjectSlug, $"{composeArg} up -d".Trim());

        project.LastErrorMessage = success ? null : output;
        project.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        TempData[success ? "Success" : "Error"] = success
            ? "Uygulama başlatıldı."
            : "Başlatma sırasında hata oluştu.";

        return RedirectToAction(nameof(Details), new { id });
    }

    // Durdur (docker compose stop) [MEVCUT SİSTEM KORUNDU]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Stop(int id)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);
        if (project == null) return NotFound();

        var composeArg = GetComposeFileArg(project);
        var (success, output) = await _deploymentService.RunComposeCommandAsync(
            project.DirectoryPath, project.ProjectSlug, $"{composeArg} stop".Trim());

        project.LastErrorMessage = success ? null : output;
        project.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        TempData[success ? "Success" : "Error"] = success
            ? "Uygulama durduruldu."
            : "Durdurma sırasında hata oluştu.";

        return RedirectToAction(nameof(Details), new { id });
    }

    // Güncelle - ZIP (Yeni .zip ile dosyaları yenile ve build alıp tekrar başlat) [MEVCUT SİSTEM KORUNDU]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, IFormFile? zipFile)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);
        if (project == null) return NotFound();

        if (zipFile == null || zipFile.Length == 0 ||
            !Path.GetExtension(zipFile.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = "Güncelleme için geçerli bir .zip dosyası seçin.";
            return RedirectToAction(nameof(Details), new { id });
        }

        try
        {
            await _deploymentService.RunComposeCommandAsync(project.DirectoryPath, project.ProjectSlug, "down");

            var safeProjectDir = _deploymentService.GetSafeProjectDirectory(project.ProjectSlug);
            var workingDir = await _deploymentService.ExtractZipSafelyAsync(zipFile, safeProjectDir);
            project.DirectoryPath = workingDir;

            var (success, output) = await _deploymentService.RunComposeCommandAsync(
                workingDir, project.ProjectSlug, "up -d --build");

            project.LastErrorMessage = success ? null : output;
            project.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            TempData[success ? "Success" : "Error"] = success
                ? "Uygulama yeni paket ile güncellendi ve yeniden başlatıldı."
                : "Güncelleme sonrasında başlatılırken hata oluştu.";
        }
        catch (Exception ex)
        {
            project.LastErrorMessage = ex.Message;
            project.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            TempData["Error"] = $"Güncelleme başarısız: {ex.Message}";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    // Sil (Container'ları, imajları ve klasörü tamamen sil) [MEVCUT SİSTEM KORUNDU]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);
        if (project == null) return NotFound();

        if (Directory.Exists(project.DirectoryPath))
        {
            var composeArg = GetComposeFileArg(project);
            await _deploymentService.RunComposeCommandAsync(
                project.DirectoryPath, project.ProjectSlug, $"{composeArg} down --rmi local -v".Trim());
        }

        _deploymentService.DeleteProjectDirectorySafely(project.ProjectSlug);

        _db.DeployedProjects.Remove(project);
        await _db.SaveChangesAsync();

        TempData["Success"] = $"'{project.Name}' ve tüm kaynakları tamamen silindi.";
        return RedirectToAction(nameof(Index));
    }

    // Canlı Log API [MEVCUT SİSTEM KORUNDU]
    [HttpGet]
    public async Task<IActionResult> Logs(int id, string? service = null, int tail = 200)
    {
        var project = await EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.DeployedProjects, p => p.Id == id);
        if (project == null) return NotFound();

        var logs = await _deploymentService.GetProjectLogsAsync(
            project.DirectoryPath, project.ProjectSlug, service, tail);

        return Content(logs, "text/plain");
    }

    private static string GetComposeFileArg(DeployedProject project)
    {
        if (!project.IsGitProject || string.IsNullOrWhiteSpace(project.ComposeFilePath))
            return string.Empty;

        var fileName = Path.GetFileName(project.ComposeFilePath);
        return string.IsNullOrWhiteSpace(fileName) ? string.Empty : $"-f \"{fileName}\"";
    }

    private static async Task<string> ResolveEnvContentAsync(string? envContent, IFormFile? envFile)
    {
        if (envFile != null && envFile.Length > 0)
        {
            using var reader = new StreamReader(envFile.OpenReadStream());
            return await reader.ReadToEndAsync();
        }

        return envContent ?? string.Empty;
    }
}