namespace DockerAppDeployer.Models;

public class ContainerStatusInfo
{
    public string Name { get; set; } = string.Empty;
    public string Service { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;   // running, exited, restarting vb.
    public string Status { get; set; } = string.Empty;  // Up 2 hours, Exited (1) vb.
    public string Ports { get; set; } = string.Empty;
}

public class ProjectListItemViewModel
{
    public DeployedProject Project { get; set; } = null!;
    public int TotalContainers { get; set; }
    public int RunningContainers { get; set; }
    public string SummaryState { get; set; } = "Durduruldu"; // Çalışıyor, Kısmi Çalışıyor, Hata, Durduruldu
}

public class ProjectDetailsViewModel
{
    public DeployedProject Project { get; set; } = null!;
    public List<ContainerStatusInfo> Containers { get; set; } = new();
}