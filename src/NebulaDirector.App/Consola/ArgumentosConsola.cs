// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Consola;

public abstract record ComandoConsola;
public sealed record ComandoAyuda : ComandoConsola;
public sealed record ComandoDiscos : ComandoConsola;
public sealed record ComandoSalud(int Disco, bool Completo = false) : ComandoConsola;
public sealed record ComandoCopia(string Origen, string Destino, ConflictMode Conflictos, bool UsarInstantanea) : ComandoConsola;
public sealed record ComandoClon(int DiscoOrigen, int DiscoDestino, PartitionStyleKind? Convertir, string ConfirmarSerie) : ComandoConsola;

/// <summary>Comparación de la serie confirmada con la del disco Destino.</summary>
public static class SerieDestino
{
    /// <summary>Lo que se compara: la serie del disco o, si no tiene, su UniqueId.</summary>
    public static string? Esperada(DiskInfo d) =>
        !string.IsNullOrWhiteSpace(d.Serial) ? d.Serial!.Trim()
        : !string.IsNullOrWhiteSpace(d.UniqueId) ? d.UniqueId!.Trim() : null;

    public static bool UsaUniqueId(DiskInfo d) => string.IsNullOrWhiteSpace(d.Serial);

    /// <summary>Sin distinguir mayúsculas y sin espacios al principio ni al final.</summary>
    public static bool Coincide(DiskInfo d, string? dada)
    {
        var esperada = Esperada(d);
        if (esperada is null || string.IsNullOrWhiteSpace(dada)) return false;
        return string.Equals(esperada, dada.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Resultado: o hay Comando, o hay una clave de error (de los .resx) con sus argumentos.</summary>
public sealed record ResultadoArgumentos(ComandoConsola? Comando, string? ClaveError = null, object[]? ArgsError = null);

public static class ArgumentosConsola
{
    /// <summary>Saca --yes / -y de los argumentos (vale para todos los comandos) y dice si estaba.</summary>
    public static bool QuitarSi(ref string[] args)
    {
        var sin = args.Where(a => !(a.Equals("--yes", StringComparison.OrdinalIgnoreCase) || a.Equals("-y", StringComparison.OrdinalIgnoreCase))).ToArray();
        var estaba = sin.Length != args.Length;
        args = sin;
        return estaba;
    }

    public static ResultadoArgumentos Parsear(string[] args)
    {
        if (args.Length == 0) return new(new ComandoAyuda());

        var nombre = args[0].ToLowerInvariant();
        if (nombre is "--help" or "-h" or "-?" or "/?" or "help") return new(new ComandoAyuda());
        if (nombre == "part") return ParserPart.Parsear(args[1..]);
        if (nombre == "zfs") return ParserZfs.Parsear(args[1..]);
        if (nombre == "raid") return ParserRaid.Parsear(args[1..]);
        if (Addons.Anfitrion.Actual?.Parsear(nombre, args[1..]) is { } deAddon) return deAddon;

        // Separa opciones (--x o --x=valor) de posicionales.
        var posicionales = new List<string>();
        var opciones = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var validas = OpcionesValidas(nombre);
        if (validas is null) return Error("cli.err.desconocido", args[0]);

        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) { posicionales.Add(a); continue; }

            string clave = a, valor = "";
            var eq = a.IndexOf('=');
            if (eq > 0) { clave = a[..eq]; valor = a[(eq + 1)..]; }
            if (!validas.TryGetValue(clave.ToLowerInvariant(), out var llevaValor)) return Error("cli.err.opcion", a);
            if (llevaValor && eq < 0)
            {
                if (i + 1 >= args.Length) return Error("cli.err.valor", clave, "");
                valor = args[++i];
            }
            opciones[clave.ToLowerInvariant()] = llevaValor ? valor : null;
        }

        switch (nombre)
        {
            case "disks":
                return posicionales.Count == 0 ? new(new ComandoDiscos()) : Error("cli.err.sobran", string.Join(' ', posicionales));

            case "health":
                if (posicionales.Count < 1) return Error("cli.err.faltan", nombre);
                if (posicionales.Count > 1) return Error("cli.err.sobran", string.Join(' ', posicionales.Skip(1)));
                return int.TryParse(posicionales[0], out var d) && d >= 0 ? new(new ComandoSalud(d, opciones.ContainsKey("--full"))) : Error("cli.err.disco", posicionales[0]);

            case "surface":
                if (posicionales.Count < 1) return Error("cli.err.faltan", nombre);
                if (posicionales.Count > 1) return Error("cli.err.sobran", string.Join(' ', posicionales.Skip(1)));
                return int.TryParse(posicionales[0], out var ds) && ds >= 0 ? new(new ComandoSuperficie(ds)) : Error("cli.err.disco", posicionales[0]);

            case "chkdsk":
            {
                if (posicionales.Count < 1) return Error("cli.err.faltan", nombre);
                if (posicionales.Count > 1) return Error("cli.err.sobran", string.Join(' ', posicionales.Skip(1)));
                var l = posicionales[0].TrimEnd(':');
                if (l.Length != 1 || !char.IsAsciiLetter(l[0])) return Error("cli.err.letra", posicionales[0]);
                var modos = new[] { "--scan", "--spotfix", "--fix" }.Where(opciones.ContainsKey).ToList();
                if (modos.Count > 1) return Error("cli.err.modos", string.Join(' ', modos));
                var mc = modos.Count == 0 || modos[0] == "--scan" ? VolumeCheckMode.Scan : modos[0] == "--spotfix" ? VolumeCheckMode.SpotFix : VolumeCheckMode.Fix;
                return new(new ComandoChequeo(char.ToUpperInvariant(l[0]), mc));
            }

            case "copy":
            {
                if (posicionales.Count < 2) return Error("cli.err.faltan", nombre);
                if (posicionales.Count > 2) return Error("cli.err.sobran", string.Join(' ', posicionales.Skip(2)));
                var modo = ConflictMode.Ask;
                if (opciones.TryGetValue("--conflicts", out var c))
                {
                    if (string.Equals(c, "ask", StringComparison.OrdinalIgnoreCase)) modo = ConflictMode.Ask;
                    else if (string.Equals(c, "auto", StringComparison.OrdinalIgnoreCase)) modo = ConflictMode.Automatic;
                    else return Error("cli.err.valor", "--conflicts", c ?? "");
                }
                return new(new ComandoCopia(posicionales[0], posicionales[1], modo, !opciones.ContainsKey("--no-snapshot")));
            }

            case "clone":
            {
                if (posicionales.Count < 2) return Error("cli.err.faltan", nombre);
                if (posicionales.Count > 2) return Error("cli.err.sobran", string.Join(' ', posicionales.Skip(2)));
                if (!int.TryParse(posicionales[0], out var o) || o < 0) return Error("cli.err.disco", posicionales[0]);
                if (!int.TryParse(posicionales[1], out var de) || de < 0) return Error("cli.err.disco", posicionales[1]);
                PartitionStyleKind? conv = null;
                if (opciones.TryGetValue("--convert", out var cv))
                {
                    if (string.Equals(cv, "mbr", StringComparison.OrdinalIgnoreCase)) conv = PartitionStyleKind.Mbr;
                    else if (string.Equals(cv, "gpt", StringComparison.OrdinalIgnoreCase)) conv = PartitionStyleKind.Gpt;
                    else return Error("cli.err.valor", "--convert", cv ?? "");
                }
                // El motor borra el Destino: la palabra tiene que ser exacta (BORRAR o ERASE, en mayúsculas).
                if (!opciones.TryGetValue("--confirm", out var conf) || conf is not ("BORRAR" or "ERASE"))
                    return Error("cli.err.confirm");
                if (!opciones.TryGetValue("--confirm-serial", out var serie) || string.IsNullOrWhiteSpace(serie))
                    return Error("cli.err.confirmserial");
                return new(new ComandoClon(o, de, conv, serie.Trim()));
            }

            case "convert":
                return ParserConvertir.Parsear(posicionales, opciones);
        }
        return Error("cli.err.desconocido", args[0]);
    }

    // opción -> ¿lleva valor?
    private static Dictionary<string, bool>? OpcionesValidas(string comando) => comando switch
    {
        "copy" => new() { ["--conflicts"] = true, ["--no-snapshot"] = false },
        "clone" => new() { ["--convert"] = true, ["--confirm"] = true, ["--confirm-serial"] = true },
        "convert" => new() { ["--to"] = true, ["--confirm"] = true, ["--confirm-serial"] = true },
        "disks" => new(),
        "health" => new() { ["--full"] = false },
        "surface" => new(),
        "chkdsk" => new() { ["--scan"] = false, ["--spotfix"] = false, ["--fix"] = false },
        _ => null,
    };

    private static ResultadoArgumentos Error(string clave, params object[] args) => new(null, clave, args);
}
