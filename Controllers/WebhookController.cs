using System.Text.Json;
using DockerAppDeployer.Context;
using DockerAppDeployer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AppDeployer.Controllers;

[AllowAnonymous]
[Route("Webhook")]
public class WebhookController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IServiceScopeFactory _scopeFactory;

    public WebhookController(ApplicationDbContext db, IServiceScopeFactory scopeFactory)
    {
        _db = db;
        _scopeFactory = scopeFactory;
    }

    // POST: /Webhook/Trigger/{token}
    [HttpPost("Trigger/{token}")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Trigger(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return BadRequest(new { message = "Geçersiz webhook anahtarı." });

        var project = await EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
            _db.DeployedProjects,
            p => p.IsGitProject && p.IsWebhookEnabled && p.WebhookToken == token);

        if (project == null)
            return NotFound(new { message = "Aktif webhook bulunamadı." });

        // GitHub veya Gitea'dan gelen JSON gövdesini oku (varsa branch/ref kontrolü yap)
        string? pushedRef = null;
        try
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();
            if (!string.IsNullOrWhiteSpace(body) && body.TrimStart().StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("ref", out var refProp))
                {
                    pushedRef = refProp.GetString(); // Örn: "refs/heads/main"
                }
            }
        }
        catch
        {
            // Gövde JSON değilse (örneğin manuel curl POST isteği) yine de tetikle
        }

        // Eğer webhook payload içinde ref varsa ve proje bir branch hedefliyorsa eşleşmeyi kontrol et
        if (!string.IsNullOrWhiteSpace(pushedRef) && !string.IsNullOrWhiteSpace(project.GitReference))
        {
            var targetRef = project.GitReference.Trim();
            var normalizedTarget = targetRef.StartsWith("refs/", StringComparison.OrdinalIgnoreCase)
                ? targetRef
                : $"refs/heads/{targetRef}";

            // Hem tam ref (refs/heads/main) hem tag (refs/tags/v1.0) hem kısa ad eşleşmesini kontrol et
            bool isMatch = pushedRef.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
                           pushedRef.Equals($"refs/tags/{targetRef}", StringComparison.OrdinalIgnoreCase) ||
                           pushedRef.Equals(targetRef, StringComparison.OrdinalIgnoreCase);

            if (!isMatch)
            {
                return Ok(new
                {
                    message = $"Push algılandı ({pushedRef}) ancak hedef referans ({targetRef}) ile eşleşmediği için atlandı."
                });
            }
        }

        var projectId = project.Id;

        // GitHub/Gitea timeout almaması için deployment işlemini arka planda güvenli scope içinde başlat
        _ = Task.Run(async () =>
        {
            using var scope = _scopeFactory.CreateScope();
            var scopedDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var gitService = scope.ServiceProvider.GetRequiredService<GitDeploymentService>();

            var projectLock = gitService.GetProjectLock(projectId);
            await projectLock.WaitAsync();

            try
            {
                var targetProject = await EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                    scopedDb.DeployedProjects, p => p.Id == projectId);

                if (targetProject == null) return;

                // envContent: null geçiyoruz ki sunucuda kayıtlı mevcut .env dosyası korunsun
                var (success, output, workingDir) = await gitService.CloneAndDeployAsync(targetProject, envContent: null);

                targetProject.DirectoryPath = workingDir;
                targetProject.LastErrorMessage = success ? null : output;
                targetProject.UpdatedAt = DateTime.UtcNow;

                await scopedDb.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                var targetProject = await EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                    scopedDb.DeployedProjects, p => p.Id == projectId);

                if (targetProject != null)
                {
                    targetProject.LastErrorMessage = $"Webhook Deployment Hatası: {ex.Message}";
                    targetProject.UpdatedAt = DateTime.UtcNow;
                    await scopedDb.SaveChangesAsync();
                }
            }
            finally
            {
                projectLock.Release();
            }
        });

        return Accepted(new { message = "Deployment kuyruğa alındı ve başlatıldı." });
    }
}