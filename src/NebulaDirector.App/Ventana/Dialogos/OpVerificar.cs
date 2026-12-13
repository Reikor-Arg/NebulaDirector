// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Verificar el sistema de archivos con chkdsk: solo lectura (/scan), corregir puntos (/spotfix) o corregir y buscar sectores (/f /r).</summary>
internal sealed class OpVerificar : DialogoOp
{
    private readonly PartitionRef _ref;
    private readonly PartitionInfo _info;
    private readonly IDiskLayout? _layout;
    private readonly string _objetivo;
    private readonly RadioButton _scan = new() { Text = Textos.T("ui.op.chk.opcion.scan"), Checked = true, AutoSize = true };
    private readonly RadioButton _spot = new() { Text = Textos.T("ui.op.chk.opcion.spotfix"), AutoSize = true };
    private readonly RadioButton _fix = new() { Text = Textos.T("ui.op.chk.opcion.fix"), AutoSize = true };

    /// <param name="layout">Para releer los discos antes de planear y antes de lanzar chkdsk (que puede desmontar el volumen) y comprobar que sigue siendo la partición elegida.</param>
    public OpVerificar(Servicios s, DiskView disco, PartitionView p, IDiskLayout? layout = null)
        : base(s, "ui.op.verificar.titulo", Textos.T("ui.op.verificar.desc"),
               Textos.T("ui.op.subtitulo.part", p.Info.Number, disco.Disk.Number, Descripciones.Nombre(p), Formato.Bytes(p.Info.Length)), 440)
    {
        _ref = Pedidos.Ref(disco, p);
        _info = p.Info;
        _layout = layout;
        _objetivo = p.Info.DriveLetter is { Length: > 0 } l ? Descripciones.Letra(l) : Descripciones.Nombre(p);
        var f = new Formulario();
        foreach (var r in new[] { _scan, _spot, _fix }) { r.Margin = new Padding(0, 6, 0, 6); f.Ancha(r); }
        Montar(f);
    }

    protected override IOperacionUi Armar()
    {
        var chk = S.Chequeo ?? throw new ValidacionOp(Textos.T("ui.op.sinservicio"));
        var modo = _fix.Checked ? VolumeCheckMode.Fix : _spot.Checked ? VolumeCheckMode.SpotFix : VolumeCheckMode.Scan;
        bool espera;
        try { espera = chk is VolumeCheck real && real.WaitsForRestart(_ref, modo); }
        catch (InvalidOperationException e) { throw new ValidacionOp(e.Message); }
        return new OperacionChequeo(chk, _ref, modo, _objetivo, espera, S.Informes, Operaciones.DirInformes,
            _layout is null ? null : () => Identidad.Revalidar(_layout.Read(), _ref.Disk, _info) is { } clave ? Textos.T(clave) : null);
    }
}
