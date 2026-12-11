namespace TrueCopyClone.Core.Contracts;

public enum HealthStatus { Ok, Warning, Bad, Unknown }

public sealed record DiskHealth(int DiskNumber, string Model, string? Serial, HealthStatus Status, IReadOnlyList<string> Findings);

public interface IHealthChecker
{
    DiskHealth Check(int diskNumber);
}
