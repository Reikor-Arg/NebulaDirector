// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>zfs install.</summary>
public sealed record ComandoZfsInstalar : ComandoConsola;

/// <summary>zfs status (o zfs sin subcomando: la ayuda).</summary>
public sealed record ComandoZfsEstado(bool Ayuda = false) : ComandoConsola;

/// <summary>zfs create. Miembros: (número de disco, número de partición) tal como los muestra part list.</summary>
public sealed record ComandoZfsCrear(string Pool, IReadOnlyList<(int Disco, int Particion)> Miembros, ZpoolLayout Layout, char? Letra,
                                     string? Confirmar, IReadOnlyList<string> Series) : ComandoConsola;

/// <summary>zfs scrub | export | import | destroy. Pool puede faltar solo en import (lista los pools importables).</summary>
public sealed record ComandoZfsPool(string Sub, string? Pool, string? Confirmar = null, IReadOnlyList<string>? Series = null) : ComandoConsola;

public static partial class ParserZfs
{
    // subcomando -> (posicionales mínimos, máximos, opciones: nombre -> ¿lleva valor?)
    private static readonly Dictionary<string, (int Min, int Max, Dictionary<string, bool> Opc)> Tabla = new()
    {
        ["install"] = (0, 0, new()),
        ["status"] = (0, 0, new()),
        ["create"] = (2, int.MaxValue, new() { ["--layout"] = true, ["--letter"] = true, ["--confirm"] = true, ["--confirm-serial"] = true }),
        ["scrub"] = (1, 1, new()),
        ["export"] = (1, 1, new()),
        ["import"] = (0, 1, new()),
        ["destroy"] = (1, 1, new() { ["--confirm"] = true, ["--confirm-serial"] = true }),
    };

    [GeneratedRegex(@"^(\d+):(\d+)$")]
    private static partial Regex MiembroRx();

    [GeneratedRegex(@"^\d{1,20}$")]
    private static partial Regex IdRx();

    /// <summary>args = lo que viene después de "zfs". Para enchufarlo en ArgumentosConsola: <c>if (nombre == "zfs") return ParserZfs.Parsear(args[1..]);</c></summary>
    public static ResultadoArgumentos Parsear(string[] args)
    {
        if (args.Length == 0 || args[0].ToLowerInvariant() is "help" or "--help" or "-h") return new(new ComandoZfsEstado(true));
        var sub = args[0].ToLowerInvariant();
        if (!Tabla.TryGetValue(sub, out var def)) return Error("zfs.cli.err.sub", args[0]);

        var pos = new List<string>();
        var opc = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) { pos.Add(a); continue; }
            string clave = a, valor = "";
            var eq = a.IndexOf('=');
            if (eq > 0) { clave = a[..eq]; valor = a[(eq + 1)..]; }
            if (!def.Opc.TryGetValue(clave.ToLowerInvariant(), out var llevaValor)) return Error("cli.err.opcion", a);
            if (llevaValor && eq < 0)
            {
                if (i + 1 >= args.Length) return Error("cli.err.valor", clave, "");
                valor = args[++i];
            }
            opc[clave.ToLowerInvariant()] = llevaValor ? valor : null;
        }
        if (pos.Count < def.Min) return Error("cli.err.faltan", "zfs " + sub);
        if (pos.Count > def.Max) return Error("cli.err.sobran", string.Join(' ', pos.Skip(def.Max)));

        string? Val(string k) => opc.TryGetValue(k, out var v) ? v : null;
        var conf = Val("--confirm");
        var series = (Val("--confirm-serial") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        switch (sub)
        {
            case "install": return new(new ComandoZfsInstalar());
            case "status": return new(new ComandoZfsEstado());
            case "scrub" or "export":
                return ZpoolCli.IsValidPoolName(pos[0]) ? new(new ComandoZfsPool(sub, pos[0])) : Error("zfs.err.nombre", pos[0]);
            case "import":
                if (pos.Count == 0) return new(new ComandoZfsPool(sub, null));
                return ZpoolCli.IsValidPoolName(pos[0]) || IdRx().IsMatch(pos[0]) ? new(new ComandoZfsPool(sub, pos[0])) : Error("zfs.err.nombre", pos[0]);
            case "destroy":
                if (!ZpoolCli.IsValidPoolName(pos[0])) return Error("zfs.err.nombre", pos[0]);
                if (conf is not ("BORRAR" or "ERASE") || series.Length == 0) return Error("zfs.cli.err.confirm");
                return new(new ComandoZfsPool(sub, pos[0], conf, series));
        }

        // create <pool> <disco>:<partición>...
        if (!ZpoolCli.IsValidPoolName(pos[0])) return Error("zfs.err.nombre", pos[0]);
        var miembros = new List<(int, int)>();
        foreach (var m in pos.Skip(1))
        {
            var r = MiembroRx().Match(m);
            if (!r.Success || !int.TryParse(r.Groups[1].Value, out var d) || !int.TryParse(r.Groups[2].Value, out var p) || p < 1) return Error("zfs.cli.err.miembro", m);
            if (miembros.Contains((d, p))) return Error("zfs.cli.err.miembro.repetido", m);
            miembros.Add((d, p));
        }
        if (miembros.Count == 0) return Error("cli.err.faltan", "zfs create");

        var layout = ZpoolLayout.Stripe;
        if (opc.ContainsKey("--layout"))
        {
            var l = Val("--layout")?.ToLowerInvariant();
            if (l is "stripe") layout = ZpoolLayout.Stripe;
            else if (l is "mirror") layout = ZpoolLayout.Mirror;
            else if (l is "raidz1") layout = ZpoolLayout.RaidZ1;
            else if (l is "raidz2") layout = ZpoolLayout.RaidZ2;
            else if (l is "raidz3") layout = ZpoolLayout.RaidZ3;
            else return Error("cli.err.valor", "--layout", Val("--layout") ?? "");
        }
        char? letra = null;
        if (opc.ContainsKey("--letter"))
        {
            var l = Val("--letter")?.Trim().TrimEnd(':');
            if (l is not { Length: 1 } || !char.IsAsciiLetter(l[0])) return Error("cli.err.letra", Val("--letter") ?? "");
            letra = char.ToUpperInvariant(l[0]);
        }
        if (conf is not ("BORRAR" or "ERASE") || series.Length == 0) return Error("zfs.cli.err.confirm");
        return new(new ComandoZfsCrear(pos[0], miembros, layout, letra, conf, series));
    }

    private static ResultadoArgumentos Error(string clave, params object[] args) => new(null, clave, args);
}
