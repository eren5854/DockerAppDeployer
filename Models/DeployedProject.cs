using System.ComponentModel.DataAnnotations;

namespace DockerAppDeployer.Models;

public class DeployedProject
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    // Klasör adı ve Docker Compose proje adı için güvenli (boşluksuz, küçük harf) anahtar
    // Örn: "eticaret-api" -> Docker'da "deployer_eticaret-api" olarak çalışacak
    [Required]
    [MaxLength(100)]
    public string ProjectSlug { get; set; } = string.Empty;

    // Sadece DEPLOYMENTS_ROOT_PATH altındaki tam yol
    [Required]
    public string DirectoryPath { get; set; } = string.Empty;

    public string? LastErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // --- Git & Webhook Alanları ---
    public bool IsGitProject { get; set; } = false;

    [MaxLength(500)]
    public string? GitRepoUrl { get; set; }

    // Örn: main, master, refs/tags/v1.0
    [MaxLength(150)]
    public string? GitReference { get; set; }

    // Repo köküne göre compose dosyasının yolu (Örn: docker-compose.yaml veya deploy/docker-compose.prod.yml)
    [MaxLength(250)]
    public string? ComposeFilePath { get; set; }

    public bool IsPrivateRepo { get; set; } = false;

    [MaxLength(150)]
    public string? GitUsername { get; set; }

    // DataProtection ile şifrelenmiş Access Token
    public string? EncryptedGitToken { get; set; }

    public bool IsWebhookEnabled { get; set; } = false;

    [MaxLength(100)]
    public string? WebhookToken { get; set; }
}