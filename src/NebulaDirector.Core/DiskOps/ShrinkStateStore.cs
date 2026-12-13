// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.DiskOps;

/// <summary>Cambios que se pueden pedir sobre el sistema para liberar más espacio al achicar Windows.</summary>
public enum SystemTweak { Hibernation, PagingFile, ShadowCopies }

/// <summary>Un cambio que el usuario marcó y que se aplicó: qué era antes (<see cref="Saved"/>) para poder devolverlo.</summary>
public sealed record AppliedTweak(SystemTweak Kind, char Letter, DateTime WhenUtc, bool NeedsReboot, Dictionary<string, string> Saved);

/// <summary>
/// Lista de lo que se cambió, en <c>%ProgramData%\NebulaDirector\estado\achicar-sistema.json</c> (carpeta solo para administradores).
/// Se escribe ANTES de tocar el sistema, para que "Restaurar lo que cambié" funcione aunque el programa se cierre o se reinicie la PC.
/// </summary>
public sealed class ShrinkStateStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string? _dir;

    public ShrinkStateStore(string? dir = null) { _dir = dir; }

    public string FilePath => Path.Combine(_dir ?? SecureDir.Get("estado"), "achicar-sistema.json");

    public IReadOnlyList<AppliedTweak> Read()
    {
        lock (Gate)
        {
            var path = FilePath;
            if (!File.Exists(path)) return Array.Empty<AppliedTweak>();
            try { return JsonSerializer.Deserialize<List<AppliedTweak>>(File.ReadAllText(path), Json) ?? new(); }
            catch (JsonException) { return Array.Empty<AppliedTweak>(); }
        }
    }

    private void Write(List<AppliedTweak> list)
    {
        var path = FilePath;
        if (list.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
        File.Move(tmp, path, true);
    }

    public void Add(AppliedTweak t)
    {
        lock (Gate)
        {
            var list = Read().ToList();
            list.RemoveAll(x => x.Kind == t.Kind);
            list.Add(t);
            Write(list);
        }
    }

    public void Remove(SystemTweak kind)
    {
        lock (Gate) { var list = Read().ToList(); list.RemoveAll(x => x.Kind == kind); Write(list); }
    }
}
