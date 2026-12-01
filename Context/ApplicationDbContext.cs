using DockerAppDeployer.Models;
using Microsoft.EntityFrameworkCore;

namespace DockerAppDeployer.Context;

public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<DeployedProject> DeployedProjects => Set<DeployedProject>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<DeployedProject>()
            .HasIndex(p => p.ProjectSlug)
            .IsUnique();

        modelBuilder.Entity<DeployedProject>()
            .HasIndex(p => p.WebhookToken)
            .IsUnique();
    }
}
