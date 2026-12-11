// TEMPORAL: stubs para compilar la App mientras otros agentes hacen las clases reales. Se borra al integrar.
using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Core.Copy
{
    public sealed class CopyEngine : ICopyEngine
    {
        public CopyEngine(ISnapshotProvider snapshots) { }
        public Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct)
            => throw new NotImplementedException();
    }
}

namespace TrueCopyClone.Core.Snapshots
{
    public sealed class VssSnapshotProvider : ISnapshotProvider
    {
        public ISnapshot Create(string volumeRoot) => throw new NotImplementedException();
    }
}

namespace TrueCopyClone.Core.Health
{
    public sealed class SmartHealthChecker : IHealthChecker
    {
        public DiskHealth Check(int diskNumber) => diskNumber == 2
            ? new DiskHealth(2, "Seagate Expansion (falso)", "SN-FALSO-2", HealthStatus.Warning, new[] { "Sectores reasignados: 12 (dato falso)" })
            : new DiskHealth(diskNumber, "Disco falso " + diskNumber, "SN-FALSO-" + diskNumber, HealthStatus.Ok, Array.Empty<string>());
    }
}

namespace TrueCopyClone.Core.Disks
{
    public sealed class DiskEnumerator : IDiskEnumerator
    {
        private const long Gb = 1024L * 1024 * 1024;

        public IReadOnlyList<DiskInfo> GetDisks() => new[]
        {
            Disco(0, "Samsung SSD 970 EVO (falso)", 465 * Gb, true, true, "C:"),
            Disco(1, "WD Blue 1TB (falso)", 931 * Gb, false, false, "E:"),
            Disco(2, "Seagate Expansion 2TB (falso)", 1863 * Gb, false, false, "F:"),
        };

        public int GetDiskNumberForPath(string path) => path.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? 0
            : path.StartsWith("E", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

        private static DiskInfo Disco(int n, string model, long size, bool boot, bool system, string letra) =>
            new(n, model, "SN-FALSO-" + n, size, 512, 4096, PartitionStyleKind.Gpt, boot, system, new[]
            {
                new PartitionInfo(1, 1024 * 1024, 100 * 1024 * 1024, null, null, null, false, null, "FAT32", null),
                new PartitionInfo(2, 200 * 1024 * 1024, size - 300L * 1024 * 1024, null, null, null, false, letra, "NTFS", letra + "\\"),
            });
    }
}

namespace TrueCopyClone.Core.Reporting
{
    public sealed class HtmlReportWriter : IReportWriter
    {
        public string WriteHtml(Report report, string directory) => throw new NotImplementedException();
    }
}

namespace TrueCopyClone.Core.Clone
{
    public sealed class CloneEngine : ICloneEngine
    {
        public CloneEngine(IDiskEnumerator disks, ISnapshotProvider snapshots, ICopyEngine copy) { }
        public ClonePlan Plan(CloneOptions options) => throw new NotImplementedException();
        public Task<Report> RunAsync(ClonePlan plan, IProgressSink progress, CancellationToken ct) => throw new NotImplementedException();
    }
}
