// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Conversion;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Tests.Conversion;

/// <summary>Simula la muerte del proceso: en la llamada número N (de las que modifican algo) todo deja de responder.</summary>
internal sealed class Sentinel
{
    public List<string> Trace { get; } = new();
    public int CrashAt { get; set; } = -1;
    public bool Dead { get; set; }
    public int Count { get; private set; }
    public string? FailOnce { get; set; }          // nombre exacto de la llamada que falla una vez con una excepción común
    public string? FailAlways { get; set; }
    public Action<string>? OnHit { get; set; }

    public void Check() { if (Dead) throw new IOException("proceso muerto"); }

    public void Hit(string what)
    {
        Check();
        Count++;
        if (Count == CrashAt) { Dead = true; throw new IOException("proceso muerto en " + what); }
        if (FailAlways == what || FailOnce == what)
        {
            if (FailOnce == what) FailOnce = null;
            throw new IOException("falla simulada en " + what);
        }
        Trace.Add(what);
        OnHit?.Invoke(what);
    }
}

/// <summary>Un disco GPT de 200 GiB con una partición NTFS (E:) y todo lo que toca la conversión, con estado.</summary>
internal sealed class ConvWorld : IDiskLayout, IStorageApi
{
    public const long MiB = 1024L * 1024, GiB = 1024 * MiB;
    public Sentinel S { get; }
    public DiskInfo Disk { get; set; }
    public List<PartitionInfo> Parts { get; } = new();
    /// <summary>Otros discos que ve Windows (por ejemplo un clon con la misma identidad).</summary>
    public List<DiskInfo> ExtraDisks { get; } = new();
    public LayoutFacts Facts { get; } = new();
    public HashSet<char> Letters { get; } = new() { 'C' };
    public long MinSize { get; set; } = 5 * GiB;
    public Func<Guid, bool> InUse { get; set; } = _ => false;
    public Guid AGuid { get; } = Guid.NewGuid();
    public string AVolume { get; } = @"\\?\Volume{" + Guid.NewGuid() + @"}\";

    public ConvWorld(Sentinel s, PartitionStyleKind style = PartitionStyleKind.Gpt, long usedBytes = 10 * GiB, long length = 100 * GiB, string fs = "NTFS", long diskSize = 200 * GiB)
    {
        S = s;
        Disk = new DiskInfo(1, "Disco de prueba", "SERX", diskSize, 512, 4096, style, false, false, new List<PartitionInfo>(), null);
        Parts.Add(new PartitionInfo(1, MiB, length, style == PartitionStyleKind.Gpt ? LayoutBuilder.GptBasicData : null,
            style == PartitionStyleKind.Gpt ? AGuid : null, style == PartitionStyleKind.Gpt ? null : (byte)0x07, false, "E", fs, AVolume));
        Facts.Volumes[AVolume] = ("Datos", length, length - usedBytes);
        Letters.Add('E');
    }

    public IReadOnlyList<DiskView> Read()
    {
        S.Check();
        return LayoutBuilder.Build(new[] { Disk with { Partitions = Parts.ToList() } }.Concat(ExtraDisks).ToList(), Facts);
    }

    public PartitionInfo Part(int n) => Parts.Single(p => p.Number == n);
    public PartitionInfo? At(long offset) => Parts.FirstOrDefault(p => p.Offset == offset);

    // ---- IStorageApi ----
    public void AssertDisk(DiskInfo disk) => S.Check();
    public void AssertPartition(PartitionRef partition)
    {
        S.Check();
        var p = Parts.FirstOrDefault(x => x.Number == partition.Number) ?? throw new InvalidOperationException("la partición no existe");
        if (p.Offset != partition.Offset) throw new InvalidOperationException("offset distinto");
        if (partition.GptId is { } g && p.GptId is { } c && g != c) throw new InvalidOperationException("GUID distinto");
    }

    public CreatedPartition CreatePartition(DiskInfo disk, long offset, long length, VolumeFileSystem? fs)
    {
        S.Hit($"create:{offset / MiB}:{length / MiB}");
        if (Parts.Any(p => offset < p.Offset + p.Length && p.Offset < offset + length)) throw new IOException("se pisa con otra partición");
        int n = Parts.Count == 0 ? 1 : Parts.Max(p => p.Number) + 1;
        bool gpt = Disk.Style == PartitionStyleKind.Gpt;
        Parts.Add(new PartitionInfo(n, offset, length, gpt ? LayoutBuilder.GptBasicData : null, gpt ? Guid.NewGuid() : null, gpt ? null : (byte)0x07, false, null, null, null));
        return new CreatedPartition(n, offset);
    }

    public void DeletePartition(PartitionRef partition)
    {
        S.Hit($"delete:{partition.Offset / MiB}");
        var p = Part(partition.Number);
        if (p.GptId is { } g && InUse(g)) throw new IOException("la partición es miembro de un pool");
        Parts.Remove(p);
        if (p.DriveLetter is { Length: 1 } l) Letters.Remove(l[0]);
    }

    public void FormatVolume(PartitionRef partition, VolumeFileSystem fs, string? label, bool full, bool integrity) => S.Hit("format");
    public void FormatDevDrive(PartitionRef partition, char letter, string? label)
    {
        S.Hit($"devdrive:{letter}:{label}");
        Replace(partition.Number, p => p with { FileSystem = "ReFS" });
    }
    public char? CurrentLetter(PartitionRef partition) { S.Check(); return Part(partition.Number).DriveLetter is { Length: 1 } l ? l[0] : null; }
    public string? CurrentVolumePath(PartitionRef partition) { S.Check(); return Part(partition.Number).VolumePath; }
    public IReadOnlySet<char> LettersInUse() { S.Check(); return Letters; }
    public void AssignLetter(PartitionRef partition, char letter)
    {
        S.Hit($"letra+:{letter}");
        if (!Letters.Add(letter)) throw new IOException("letra en uso");
        Replace(partition.Number, p => p with { DriveLetter = letter.ToString() });
    }
    public void RemoveLetter(PartitionRef partition, char letter)
    {
        S.Hit($"letra-:{letter}");
        Letters.Remove(letter);
        Replace(partition.Number, p => p with { DriveLetter = null });
    }
    public void SetLabel(PartitionRef partition, string label) => S.Hit("label");
    public (long Min, long Max) GetSupportedSize(PartitionRef partition)
    {
        S.Check();
        var p = Part(partition.Number);
        long next = Parts.Where(x => x.Offset > p.Offset).Select(x => x.Offset).DefaultIfEmpty(Disk.SizeBytes - MiB).Min();
        return (partition.Number == 1 ? MinSize : MiB, next - p.Offset);
    }
    public void ResizePartition(PartitionRef partition, long newLength)
    {
        S.Hit($"resize:{partition.Offset / MiB}:{newLength / MiB}");
        var (_, max) = GetSupportedSize(partition);
        if (newLength > max) throw new IOException("no entra");
        Replace(partition.Number, p => p with { Length = newLength });
    }
    public void Initialize(DiskInfo disk, PartitionStyleKind style) => S.Hit("init");
    public void Clean(DiskInfo disk) => S.Hit("clean");
    public void ConvertEmpty(DiskInfo disk, PartitionStyleKind target) => S.Hit("convertempty");
    public void SetActive(PartitionRef partition) => S.Hit("active");
    public void Refresh() { }

    private void Replace(int number, Func<PartitionInfo, PartitionInfo> f)
    {
        var i = Parts.FindIndex(p => p.Number == number);
        Parts[i] = f(Parts[i]);
    }

    /// <summary>Estado final comparable: (offset, largo, letra, sistema de archivos) de cada partición.</summary>
    public string Snapshot() => string.Join(" | ", Parts.OrderBy(p => p.Offset).Select(p => $"{p.Offset / MiB}:{p.Length / MiB}:{p.DriveLetter}:{p.FileSystem}"));
}

internal sealed class FakeConvZfs : IZfs
{
    private readonly Sentinel _s; private readonly ConvWorld _w;
    public Dictionary<string, (List<Guid> Vdevs, char? Letter)> Pools { get; } = new(StringComparer.OrdinalIgnoreCase);
    public FakeConvZfs(Sentinel s, ConvWorld w) { _s = s; _w = w; w.InUse = g => Pools.Values.Any(p => p.Vdevs.Contains(g)); }

    public IReadOnlyList<ZpoolInfo> ListPools()
    {
        _s.Check();
        return Pools.Select(p => new ZpoolInfo(p.Key, "ONLINE", 1, 0, ZpoolLayout.Stripe, p.Value.Vdevs.Select(v => v.ToString()).ToList())).ToList();
    }
    private void Need(Guid g) { if (!_w.Parts.Any(p => p.GptId == g)) throw new IOException("no existe la partición del vdev"); }
    public Task CreateAsync(ZpoolSpec spec, CancellationToken ct)
    {
        _s.Hit($"zpool.create:{spec.Name}:{spec.Lz4}:{spec.DriveLetter}");
        Need(spec.Targets[0].PartitionGptId);
        Pools[spec.Name] = (new List<Guid> { spec.Targets[0].PartitionGptId }, spec.DriveLetter);
        return Task.CompletedTask;
    }
    public Task AddAsync(string pool, VdevTarget target, CancellationToken ct)
    {
        _s.Hit("zpool.add"); Need(target.PartitionGptId);
        if (!Pools[pool].Vdevs.Contains(target.PartitionGptId)) Pools[pool].Vdevs.Add(target.PartitionGptId);   // como el real: si ya es hoja, no repite
        return Task.CompletedTask;
    }
    public Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct)
    {
        _s.Hit("zpool.remove");
        if (!Pools[pool].Vdevs.Contains(target.PartitionGptId)) return Task.CompletedTask;   // como el real: ya no es hoja, está dado por hecho
        if (Pools[pool].Vdevs.Count < 2) throw new IOException("no se puede sacar el único vdev");
        Pools[pool].Vdevs.Remove(target.PartitionGptId); return Task.CompletedTask;
    }
    public Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct) { _s.Hit("zpool.online-e"); return Task.CompletedTask; }
    public Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct) { _s.Hit("zpool.scrub"); return Task.CompletedTask; }
    public Task ExportAsync(string pool, CancellationToken ct) { _s.Hit("zpool.export"); return Task.CompletedTask; }
    public Action? OnImport { get; set; }
    public Task ImportAsync(string pool, CancellationToken ct) { _s.Hit("zpool.import"); OnImport?.Invoke(); return Task.CompletedTask; }
    public Task DestroyAsync(string pool, CancellationToken ct) { _s.Hit("zpool.destroy"); Pools.Remove(pool); return Task.CompletedTask; }
    public bool FailPersist { get; set; }
    public Task PersistAsync(string pool, CancellationToken ct) { _s.Hit("zpool.persist:" + pool); if (FailPersist) throw new IOException("persist"); return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> ImportKnownPoolsAsync(CancellationToken ct) { _s.Hit("zpool.importknown"); return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()); }
    public ConvWorld World => _w;
}

internal sealed class FakeConvInstaller : IZfsInstaller
{
    private readonly Sentinel _s;
    public ZfsInstallState State { get; set; } = ZfsInstallState.Installed;
    public ZfsInstallState AfterInstall { get; set; } = ZfsInstallState.Installed;
    public FakeConvInstaller(Sentinel s) { _s = s; }
    public ZfsInstallState GetState() => State;
    public Task InstallAsync(IProgressSink progress, CancellationToken ct) { _s.Hit("instalar"); State = AfterInstall; return Task.CompletedTask; }
}

internal sealed class FakeConvCopy : ICopyEngine
{
    private readonly Sentinel _s;
    public Func<CopyOptions, Report>? Result { get; set; }
    public List<CopyOptions> Calls { get; } = new();
    public FakeConvCopy(Sentinel s) { _s = s; }
    public Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct)
    {
        _s.Hit("copiar");
        Calls.Add(options);
        return Task.FromResult(Result?.Invoke(options) ?? new Report { Operation = "Copia", Source = options.Source, Destination = options.Destination, BytesCopied = 10, BytesVerified = 10 });
    }
}

internal sealed class FakeVerifier : ITreeVerifier
{
    private readonly Sentinel _s;
    public IReadOnlyList<string> Differences { get; set; } = Array.Empty<string>();
    public List<(string Src, string Dst)> Calls { get; } = new();
    public Func<string> Sig { get; set; } = () => new string((char)65, 64);
    public List<string> SigRoots { get; } = new();
    public FakeVerifier(Sentinel s) { _s = s; }
    public Task<string> SignatureAsync(string root, CancellationToken ct) { _s.Hit("firma"); SigRoots.Add(root); return Task.FromResult(Sig()); }
    public Task<TreeVerifyResult> VerifyAsync(string sourceRoot, string destinationRoot, string phase, IProgressSink progress, CancellationToken ct)
    {
        _s.Hit("verificar");
        Calls.Add((sourceRoot, destinationRoot));
        return Task.FromResult(new TreeVerifyResult(3, 30, Differences));
    }
}

internal sealed class FakePoolLetter : IPoolLetter
{
    private readonly Sentinel _s; private readonly FakeConvZfs _z;
    public FakePoolLetter(Sentinel s, FakeConvZfs z) { _s = s; _z = z; }
    public bool IgnoreSet { get; set; }
    public Task SetAsync(string pool, char letter, CancellationToken ct)
    {
        _s.Hit($"zfs.driveletter:{letter}");
        if (IgnoreSet) return Task.CompletedTask;
        ApplyLetter(pool, letter);
        return Task.CompletedTask;
    }
    public Task<char?> GetAsync(string pool, CancellationToken ct) { _s.Check(); return Task.FromResult(_z.Pools[pool].Letter); }
    /// <summary>Lo que hace ZFS al cambiar la propiedad: la letra vieja se libera y la nueva se monta.</summary>
    public void ApplyLetter(string pool, char letter)
    {
        if (_z.Pools[pool].Letter is { } old) _z.World.Letters.Remove(old);
        _z.World.Letters.Add(letter);
        _z.Pools[pool] = (_z.Pools[pool].Vdevs, letter);
    }
}

internal sealed class FakeSourceLock : ISourceLock
{
    private readonly Sentinel _s;
    public bool Fail { get; set; }
    public bool ReadOnly { get; private set; }
    public FakeSourceLock(Sentinel s) { _s = s; }
    public void SetReadOnly(char letter, bool readOnly)
    {
        _s.Hit($"readonly:{letter}:{readOnly}");
        if (Fail) throw new IOException("no se pudo");
        ReadOnly = readOnly;
    }
}

internal sealed class NullSink : IProgressSink
{
    public List<string> Logs { get; } = new();
    public List<string> Phases { get; } = new();
    public void Report(ProgressInfo p) => Phases.Add(p.Phase);
    public void Log(LogLevel level, string message) => Logs.Add($"{level}:{message}");
}

/// <summary>Todo armado: mundo, fakes, planner y motor, con un directorio de diarios propio.</summary>
internal sealed class Rig : IDisposable
{
    public Sentinel S { get; } = new();
    public ConvWorld World { get; }
    public FakeConvZfs Zfs { get; }
    public FakeConvInstaller Installer { get; }
    public FakeConvCopy Copy { get; }
    public FakeVerifier Verifier { get; }
    public FakePoolLetter Letter { get; }
    public FakeSourceLock Lock { get; }
    public ConversionPlanner Planner { get; }
    public ConversionEngine Engine { get; }
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "nd-conv-" + Guid.NewGuid().ToString("N"));
    public int Confirms { get; private set; }
    public bool Decline { get; set; }

    public Rig(PartitionStyleKind style = PartitionStyleKind.Gpt, long used = 10 * ConvWorld.GiB, long length = 100 * ConvWorld.GiB, string fs = "NTFS", long diskSize = 200 * ConvWorld.GiB)
    {
        World = new ConvWorld(S, style, used, length, fs, diskSize);
        Zfs = new FakeConvZfs(S, World);
        Installer = new FakeConvInstaller(S);
        Copy = new FakeConvCopy(S);
        Verifier = new FakeVerifier(S);
        Letter = new FakePoolLetter(S, Zfs);
        Lock = new FakeSourceLock(S);
        Planner = new ConversionPlanner(World, DiskTexts.Keys, World.GetSupportedSize, () => Zfs.Pools.Keys.ToList(), Dir);
        Engine = Make();
    }

    public ConversionEngine Make() =>
        new(World, World, Planner, Zfs, Installer, Copy, Verifier, Letter, DiskTexts.Keys, Dir, Lock);

    public PartitionRef ARef() { var p = World.Part(1); return new PartitionRef(World.Disk, 1, p.Offset, p.GptId); }

    public ConversionPlan Plan(ConversionTarget t) => Engine.Plan(ARef(), t);

    public Task<ConversionConfirmation?> Confirmer(ConversionPlan plan, CancellationToken ct)
    {
        S.Check();
        Confirms++;
        S.Trace.Add("confirmar");
        return Task.FromResult<ConversionConfirmation?>(Decline ? null : ConversionConfirmation.Create(plan, "BORRAR", "SERX", DiskTexts.Keys));
    }

    public Task<Report> Run(ConversionPlan plan, ConversionEngine? engine = null, NullSink? sink = null) =>
        (engine ?? Engine).RunAsync(plan, Confirmer, sink ?? new NullSink(), CancellationToken.None);

    public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
