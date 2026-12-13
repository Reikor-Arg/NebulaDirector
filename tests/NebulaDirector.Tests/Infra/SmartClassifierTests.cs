// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Health;

namespace NebulaDirector.Tests.Infra;

public class SmartClassifierTests
{
    [Fact] public void Sin_datos_es_Unknown() =>
        Assert.Equal(HealthStatus.Unknown, SmartClassifier.Classify(new SmartData()).Status);

    [Fact] public void Datos_sanos_es_Ok()
    {
        var (s, f) = SmartClassifier.Classify(new SmartData { WmiHealthStatus = "Healthy", WearPercent = 10, Reallocated = 0, Pending = 0 });
        Assert.Equal(HealthStatus.Ok, s);
        Assert.Contains(f, x => x.Code == HealthFindingCodes.None);
    }

    [Fact] public void Prediccion_de_falla_es_Bad() =>
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(new SmartData { PredictFailure = true }).Status);

    [Fact] public void Pendientes_es_Bad() =>
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(new SmartData { Pending = 3 }).Status);

    [Fact] public void Incorregibles_es_Bad() =>
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(new SmartData { Uncorrectable = 1 }).Status);

    [Fact] public void Critical_warning_NVMe_es_Bad() =>
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(new SmartData { NvmeCriticalWarning = 4 }).Status);

    [Fact] public void Reasignados_es_Warning() =>
        Assert.Equal(HealthStatus.Warning, SmartClassifier.Classify(new SmartData { Reallocated = 2 }).Status);

    [Fact] public void Desgaste_90_es_Warning() =>
        Assert.Equal(HealthStatus.Warning, SmartClassifier.Classify(new SmartData { WearPercent = 90 }).Status);

    [Fact] public void Bad_gana_sobre_Warning() =>
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(new SmartData { Reallocated = 2, Pending = 1 }).Status);

    [Fact] public void Parsea_atributos_SMART()
    {
        var vs = new byte[512];
        void Set(int slot, byte id, int raw) { int o = 2 + slot * 12; vs[o] = id; BitConverter.GetBytes(raw).CopyTo(vs, o + 5); }
        Set(0, 5, 7); Set(1, 197, 2); Set(2, 198, 1);
        var d = new SmartData();
        SmartHealthChecker.ParseAttributes(vs, d);
        Assert.Equal(7, d.Reallocated); Assert.Equal(2, d.Pending); Assert.Equal(1, d.Uncorrectable);
    }
}
