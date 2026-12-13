// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>part list (o part sin subcomando: la ayuda).</summary>
public sealed record ComandoPartListar(bool Ayuda = false) : ComandoConsola;

/// <summary>Cualquier subcomando de part que cambia algo. Disco y Particion son los números de Windows.</summary>
public sealed record ComandoPartOp(string Sub, int Disco, int Particion = 0, long? Offset = null, long? Largo = null,
                                   VolumeFileSystem? Fs = null, string? Etiqueta = null, char? Letra = null, bool QuitarLetra = false,
                                   bool Completo = false, bool DevDrive = false, bool Integridad = false,
                                   PartitionStyleKind? Estilo = null, string? Confirmar = null, string? Serie = null) : ComandoConsola;

/// <summary>Tamaños de la consola: bytes o con sufijo K, M, G, T (potencias de 1024; también KB, MB, KiB...).</summary>
public static class TamanosConsola
{
    public static long? Parsear(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim().ToUpperInvariant();
        if (t.EndsWith("IB")) t = t[..^2];
        else if (t.EndsWith('B') && t.Length > 1 && !char.IsDigit(t[^2])) t = t[..^1];
        long mult = 1;
        if (t.Length > 1 && "KMGT".IndexOf(t[^1]) >= 0)
        {
            mult = t[^1] switch { 'K' => 1L << 10, 'M' => 1L << 20, 'G' => 1L << 30, _ => 1L << 40 };
            t = t[..^1];
        }
        if (!decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) || n <= 0) return null;
        var bytes = n * mult;
        return bytes > long.MaxValue || bytes != decimal.Truncate(bytes) ? null : (long)bytes;
    }
}

public static class ParserPart
{
    // subcomando -> (posicionales, opciones: nombre -> ¿lleva valor?)
    private static readonly Dictionary<string, (int Pos, Dictionary<string, bool> Opc)> Tabla = new()
    {
        ["list"] = (0, new()),
        ["create"] = (1, new() { ["--offset"] = true, ["--length"] = true, ["--fs"] = true, ["--label"] = true, ["--letter"] = true }),
        ["delete"] = (2, new() { ["--confirm"] = true, ["--confirm-serial"] = true }),
        ["format"] = (2, new() { ["--fs"] = true, ["--label"] = true, ["--full"] = false, ["--devdrive"] = false, ["--integrity"] = false,
                                  ["--confirm"] = true, ["--confirm-serial"] = true }),
        ["letter"] = (2, new() { ["--letter"] = true, ["--remove"] = false }),
        ["label"] = (2, new() { ["--label"] = true }),
        ["resize"] = (2, new() { ["--size"] = true }),
        ["init"] = (1, new() { ["--style"] = true }),
        ["clean"] = (1, new() { ["--confirm"] = true, ["--confirm-serial"] = true }),
        ["convert"] = (1, new() { ["--to"] = true }),
        ["active"] = (2, new()),
        ["shrink-info"] = (0, new()),
        ["shrink-system"] = (0, new() { ["--to"] = true, ["--create-fs"] = true, ["--label"] = true, ["--letter"] = true, ["--confirm"] = true, ["--confirm-serial"] = true }),
    };

    /// <summary>args = lo que viene después de "part". Para enchufarlo en ArgumentosConsola: <c>if (nombre == "part") return ParserPart.Parsear(args[1..]);</c></summary>
    public static ResultadoArgumentos Parsear(string[] args)
    {
        if (args.Length == 0 || args[0].ToLowerInvariant() is "help" or "--help" or "-h") return new(new ComandoPartListar(true));
        var sub = args[0].ToLowerInvariant();
        if (!Tabla.TryGetValue(sub, out var def)) return Error("discos.cli.err.sub", args[0]);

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

        if (pos.Count < def.Pos) return Error("cli.err.faltan", "part " + sub);
        if (pos.Count > def.Pos) return Error("cli.err.sobran", string.Join(' ', pos.Skip(def.Pos)));
        if (sub == "list") return new(new ComandoPartListar());
        if (sub is "shrink-info" or "shrink-system") return ParsearAchicar(sub, opc);

        if (!int.TryParse(pos[0], out var disco) || disco < 0) return Error("cli.err.disco", pos[0]);
        var part = 0;
        if (def.Pos == 2 && (!int.TryParse(pos[1], out part) || part < 1)) return Error("cli.err.disco", pos[1]);

        string? Val(string k) => opc.TryGetValue(k, out var v) ? v : null;

        long? offset = null, largo = null;
        if (opc.ContainsKey("--offset") && (offset = TamanosConsola.Parsear(Val("--offset"))) is null) return Error("discos.cli.err.tamano", Val("--offset") ?? "");
        if (opc.ContainsKey("--length") && (largo = TamanosConsola.Parsear(Val("--length"))) is null) return Error("discos.cli.err.tamano", Val("--length") ?? "");
        if (opc.ContainsKey("--size") && (largo = TamanosConsola.Parsear(Val("--size"))) is null) return Error("discos.cli.err.tamano", Val("--size") ?? "");

        VolumeFileSystem? fs = null;
        if (opc.ContainsKey("--fs"))
        {
            fs = Val("--fs")?.ToLowerInvariant() switch
            {
                "ntfs" => VolumeFileSystem.Ntfs, "refs" => VolumeFileSystem.ReFS, "fat32" => VolumeFileSystem.Fat32,
                "exfat" => VolumeFileSystem.ExFat, _ => null,
            };
            if (fs is null) return Error("discos.cli.err.fs", Val("--fs") ?? "");
        }

        char? letra = null;
        if (opc.ContainsKey("--letter"))
        {
            var l = Val("--letter")?.Trim().TrimEnd(':');
            if (l is not { Length: 1 } || !char.IsAsciiLetter(l[0])) return Error("discos.cli.err.letra", Val("--letter") ?? "");
            letra = char.ToUpperInvariant(l[0]);
        }

        PartitionStyleKind? estilo = null;
        var claveEstilo = sub == "init" ? "--style" : "--to";
        if (opc.ContainsKey(claveEstilo))
        {
            estilo = Val(claveEstilo)?.ToLowerInvariant() switch { "mbr" => PartitionStyleKind.Mbr, "gpt" => PartitionStyleKind.Gpt, _ => null };
            if (estilo is null) return Error("discos.cli.err.estilo", Val(claveEstilo) ?? "");
        }

        // Faltantes propios de cada subcomando.
        if (sub is "format" && fs is null) return Error("discos.cli.err.falta", "--fs");
        if (sub is "label" && !opc.ContainsKey("--label")) return Error("discos.cli.err.falta", "--label");
        if (sub is "resize" && largo is null) return Error("discos.cli.err.falta", "--size");
        if (sub is "init" && estilo is null) return Error("discos.cli.err.falta", "--style");
        if (sub is "convert" && estilo is null) return Error("discos.cli.err.falta", "--to");
        if (sub is "letter" && (letra is null && !opc.ContainsKey("--remove") || letra is not null && opc.ContainsKey("--remove")))
            return Error("discos.cli.err.letraoquitar");

        // Las que borran datos: la palabra y la serie tienen que venir ya en la línea (el plan puede además exigirlas).
        var conf = Val("--confirm"); var serie = Val("--confirm-serial");
        if (sub is "delete" or "format" or "clean")
            if (conf is not ("BORRAR" or "ERASE") || string.IsNullOrWhiteSpace(serie)) return Error("discos.cli.confirm");

        return new(new ComandoPartOp(sub, disco, part, offset, sub is "create" or "resize" ? largo : null, fs, Val("--label"), letra,
            opc.ContainsKey("--remove"), opc.ContainsKey("--full"), opc.ContainsKey("--devdrive"), opc.ContainsKey("--integrity"),
            estilo, conf, serie?.Trim()));
    }

    /// <summary>shrink-info no lleva nada; shrink-system pide --to (tamaño nuevo de la partición de Windows) y, si crea una partición, --create-fs con la confirmación.</summary>
    private static ResultadoArgumentos ParsearAchicar(string sub, Dictionary<string, string?> opc)
    {
        if (sub == "shrink-info") return new(new ComandoPartAchicar(true));
        string? Val(string k) => opc.TryGetValue(k, out var v) ? v : null;
        if (!opc.ContainsKey("--to")) return Error("discos.cli.err.falta", "--to");
        var a = TamanosConsola.Parsear(Val("--to"));
        if (a is null) return Error("discos.cli.err.tamano", Val("--to") ?? "");
        VolumeFileSystem? fs = null;
        if (opc.ContainsKey("--create-fs"))
        {
            fs = Val("--create-fs")?.ToLowerInvariant() switch
            {
                "ntfs" => VolumeFileSystem.Ntfs, "refs" => VolumeFileSystem.ReFS, "fat32" => VolumeFileSystem.Fat32, "exfat" => VolumeFileSystem.ExFat, _ => null,
            };
            if (fs is null) return Error("discos.cli.err.fs", Val("--create-fs") ?? "");
        }
        else if (opc.ContainsKey("--label") || opc.ContainsKey("--letter")) return Error("achicar.cli.err.sincrear");
        char? letra = null;
        if (opc.ContainsKey("--letter"))
        {
            var l = Val("--letter")?.Trim().TrimEnd(':');
            if (l is not { Length: 1 } || !char.IsAsciiLetter(l[0])) return Error("discos.cli.err.letra", Val("--letter") ?? "");
            letra = char.ToUpperInvariant(l[0]);
        }
        var conf = Val("--confirm"); var serie = Val("--confirm-serial");
        if (fs is not null && (conf is not ("BORRAR" or "ERASE") || string.IsNullOrWhiteSpace(serie))) return Error("discos.cli.confirm");
        return new(new ComandoPartAchicar(false, a, fs, Val("--label"), letra, conf, serie?.Trim()));
    }

    private static ResultadoArgumentos Error(string clave, params object[] args) => new(null, clave, args);
}
