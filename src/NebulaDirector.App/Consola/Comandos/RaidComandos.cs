// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>raid list (o raid sin subcomando: la ayuda).</summary>
public sealed record ComandoRaidListar(bool Ayuda = false) : ComandoConsola;

/// <summary>
/// raid create-space / delete-space / create-dynamic. Discos son números de Windows. Series: una por disco (--confirm-serial repetido).
/// Sub = "create-space", "delete-space" o "create-dynamic".
/// </summary>
public sealed record ComandoRaidOp(string Sub, string? Nombre, IReadOnlyList<int> Discos, ResiliencyKind? Tipo, long? Tamano, bool Delgado,
                                   DynamicVolumeKind? Dinamico, string? Confirmar, IReadOnlyList<string> Series) : ComandoConsola;

public static class ParserRaid
{
    // subcomando -> opciones (nombre -> ¿lleva valor?)
    private static readonly Dictionary<string, Dictionary<string, bool>> Tabla = new()
    {
        ["list"] = new(),
        ["create-space"] = new() { ["--type"] = true, ["--size"] = true, ["--thin"] = false, ["--confirm"] = true, ["--confirm-serial"] = true },
        ["delete-space"] = new() { ["--confirm"] = true, ["--confirm-serial"] = true },
        ["create-dynamic"] = new() { ["--confirm"] = true, ["--confirm-serial"] = true },
    };

    /// <summary>args = lo que viene después de "raid". Para ArgumentosConsola: <c>if (nombre == "raid") return ParserRaid.Parsear(args[1..]);</c></summary>
    public static ResultadoArgumentos Parsear(string[] args)
    {
        if (args.Length == 0 || args[0].ToLowerInvariant() is "help" or "--help" or "-h") return new(new ComandoRaidListar(true));
        var sub = args[0].ToLowerInvariant();
        if (!Tabla.TryGetValue(sub, out var validas)) return Error("raid.cli.err.sub", args[0]);

        var pos = new List<string>();
        var opc = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var series = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) { pos.Add(a); continue; }
            string clave = a, valor = "";
            var eq = a.IndexOf('=');
            if (eq > 0) { clave = a[..eq]; valor = a[(eq + 1)..]; }
            clave = clave.ToLowerInvariant();
            if (!validas.TryGetValue(clave, out var llevaValor)) return Error("cli.err.opcion", a);
            if (llevaValor && eq < 0)
            {
                if (i + 1 >= args.Length) return Error("cli.err.valor", clave, "");
                valor = args[++i];
            }
            if (clave == "--confirm-serial") series.Add(valor.Trim()); else opc[clave] = llevaValor ? valor : null;
        }
        string? Val(string k) => opc.TryGetValue(k, out var v) ? v : null;

        if (sub == "list")
            return pos.Count > 0 ? Error("cli.err.sobran", string.Join(' ', pos)) : new(new ComandoRaidListar());

        string? nombre = null; DynamicVolumeKind? dinamico = null;
        int primerDisco = 0;
        if (sub is "create-space" or "delete-space")
        {
            if (pos.Count < 1) return Error("cli.err.faltan", "raid " + sub);
            nombre = pos[0]; primerDisco = 1;
        }
        else
        {
            if (pos.Count < 1) return Error("cli.err.faltan", "raid " + sub);
            dinamico = pos[0].ToLowerInvariant() switch
            {
                "stripe" => DynamicVolumeKind.Striped, "mirror" => DynamicVolumeKind.Mirrored, "span" => DynamicVolumeKind.Spanned, "raid5" => DynamicVolumeKind.Raid5, _ => null,
            };
            if (dinamico is null) return Error("raid.cli.err.dinamico", pos[0]);
            primerDisco = 1;
        }

        var discos = new List<int>();
        foreach (var p in pos.Skip(primerDisco))
        {
            if (!int.TryParse(p, out var n) || n < 0) return Error("cli.err.disco", p);
            discos.Add(n);
        }
        if (sub == "delete-space" && discos.Count > 0) return Error("cli.err.sobran", string.Join(' ', discos));
        if (sub != "delete-space" && discos.Count == 0) return Error("cli.err.faltan", "raid " + sub);

        ResiliencyKind? tipo = null; long? tamano = null;
        if (sub == "create-space")
        {
            if (!opc.ContainsKey("--type")) return Error("raid.cli.err.falta", "--type");
            tipo = Val("--type")?.ToLowerInvariant() switch
            {
                "simple" => ResiliencyKind.Simple, "mirror" => ResiliencyKind.Mirror, "parity" => ResiliencyKind.Parity, _ => null,
            };
            if (tipo is null) return Error("raid.cli.err.tipo", Val("--type") ?? "");
            if (opc.ContainsKey("--size") && (tamano = TamanosConsola.Parsear(Val("--size"))) is null)
                return Error("raid.cli.err.tamano", Val("--size") ?? "");
        }

        // Todas borran datos: la palabra y una serie por disco (la cuenta exacta la revisa el comando contra los discos reales).
        var conf = Val("--confirm");
        if (conf is not ("BORRAR" or "ERASE") || series.Count == 0 || series.Any(string.IsNullOrWhiteSpace)) return Error("raid.cli.confirm");

        return new(new ComandoRaidOp(sub, nombre, discos, tipo, tamano, opc.ContainsKey("--thin"), dinamico, conf, series));
    }

    private static ResultadoArgumentos Error(string clave, params object[] args) => new(null, clave, args);
}
