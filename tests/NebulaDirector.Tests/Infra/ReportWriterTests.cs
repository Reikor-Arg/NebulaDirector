// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Reporting;

namespace NebulaDirector.Tests.Infra;

public class ReportWriterTests
{
    [Fact]
    public void Genera_archivo_escapado_y_con_fallidos_primero()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nd-infra-" + Guid.NewGuid().ToString("N"));
        try
        {
            var r = new Report { Operation = "Copia", Source = "D:\\<src>", Destination = "E:\\a&b",
                StartedUtc = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc),
                FinishedUtc = new DateTime(2026, 12, 11, 10, 1, 5, DateTimeKind.Utc),
                Aborted = true, AbortReason = "<script>alert(1)</script>", BytesCopied = 2048, BytesVerified = 2048 };
            r.Add(new ReportEntry("ok.txt", ReportStatus.Ok, null));
            r.Add(new ReportEntry("<b>skip</b>.txt", ReportStatus.Skipped, "x\"y"));
            r.Add(new ReportEntry("fail.txt", ReportStatus.Failed, "acceso denegado"));
            r.Health.Add(new DiskHealth(0, "Mod<el>", "S&N", HealthStatus.Warning, new[] { new HealthFinding("uno") }));

            var path = new HtmlReportWriter().WriteHtml(r, dir);

            Assert.True(File.Exists(path));
            Assert.Matches(@"informe-\d{8}-\d{6}\.html$", path);
            var html = File.ReadAllText(path);
            Assert.DoesNotContain("<script>", html);
            Assert.DoesNotContain("<b>skip</b>", html);
            Assert.Contains("&lt;script&gt;", html);
            Assert.Contains("Mod&lt;el&gt;", html);
            Assert.Contains("a&amp;b", html);
            Assert.DoesNotContain("http://", html);
            Assert.True(html.IndexOf("fail.txt") < html.IndexOf("skip&lt;/b&gt;.txt") || html.IndexOf("fail.txt") < html.IndexOf("&lt;b&gt;skip"));
            Assert.True(html.IndexOf("&lt;b&gt;skip") < html.IndexOf("ok.txt"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
