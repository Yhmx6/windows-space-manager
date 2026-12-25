using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace SpaceManager
{
    internal static class ReportExport
    {
        private static string Encode(string value) => WebUtility.HtmlEncode(value ?? "");
        private static string Clock(long millis)
        {
            var total = millis / 1000;
            return $"{total / 3600:D2}:{total % 3600 / 60:D2}:{total % 60:D2}";
        }
        public static void Save(Report report, string path)
        {
            if (!path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择 HTML 文件");
            var html = Make(report);
            using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(dest, new UTF8Encoding(true));
            writer.Write(html);
            writer.Flush();
            dest.Flush(true);
        }
        internal static string Make(Report r)
        {
            var t = new StringBuilder();
            t.Append(@"<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'>
<meta http-equiv='Content-Security-Policy' content=""default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'"">
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>本机使用报告</title><style>
*{box-sizing:border-box}body{margin:0 auto;max-width:1040px;background:#f5f7f7;color:#18363b;font:15px/1.8 'Segoe UI','Microsoft YaHei',sans-serif;padding:36px 4%}
small,p,footer{color:#526c70}h1{margin:.1em 0}h2{font-size:21px;margin:28px 0 8px}
header{border-top:3px solid #157c6b;padding-top:16px}.row{display:grid;grid-template-columns:repeat(3,1fr);gap:12px}
.row div{background:#fff;border:1px solid #dae6e2;padding:14px 18px;border-radius:9px}b{display:block;font-size:24px;color:#11695d}
.wrap{overflow-x:auto}table{width:100%;border-collapse:collapse;background:white;font-variant-numeric:tabular-nums}
td,th{text-align:right;padding:10px 14px;border-bottom:1px solid #dce7e5;white-space:nowrap}td:first-child,th:first-child{text-align:left;white-space:normal;overflow-wrap:anywhere}
th{background:#e4eeeb;font-size:13px}.partial{color:#98581d}footer{border-top:1px solid #cbdad7;padding-top:12px;margin-top:25px;font-size:13px}
@media(max-width:600px){.row{grid-template-columns:1fr}}@media print{body{background:white;padding:0;font-size:10pt}h2,tr{break-inside:avoid}th,td{padding:6px}.wrap{overflow:visible}}
</style></head><body><header><small>Windows 空间管理器　/　本地汇总</small><h1>本机使用报告</h1>");
            t.Append("<p>").Append(Info.Day(r.Start)).Append(" 至 ").Append(Info.Day(r.End));
            if (r.End == DateTime.Today)
                t.Append("，截至导出时");
            t.Append("　　有记录 ").Append(r.Covered).Append(" 天，缺失或不完整 ").Append(r.Incomplete).Append(" 天</p></header>");
            bool has = r.Covered > 0;
            t.Append("<div class='row'><div>前台使用时长<b>").Append(has ? Info.Duration(r.TotalMs) : "未记录")
             .Append("</b></div><div>交互式启动<b>").Append(has ? r.Launches + " 次" : "未记录")
             .Append("</b></div><div>使用过的应用<b>").Append(has ? r.Items.Count(x => x.Millis > 0) + " 个" : "未记录").Append("</b></div></div>");
            if (!string.IsNullOrEmpty(r.Comparison?.Text))
                t.Append("<p>").Append(Encode(r.Comparison.Text)).Append("</p>");
            t.Append("<h2>应用明细</h2><div class='wrap'><table><thead><tr><th>应用</th><th>前台时长</th><th>时长份额</th><th>启动次数</th><th>活跃天数</th><th>上次记录</th></tr></thead><tbody>");
            foreach (var x in r.Items)
                t.Append("<tr><td>").Append(Encode(x.Name)).Append("</td><td>").Append(Clock(x.Millis)).Append("</td><td>").Append(x.Rate)
                .Append("</td><td>").Append(x.Launches).Append("</td><td>").Append(x.Days).Append("</td><td>").Append(Encode(x.Recently)).Append("</td></tr>");
            if (r.Items.Count == 0)
                t.Append("<tr><td colspan='6'>没有可归属的前台活动。</td></tr>");
            t.Append("</tbody></table></div><h2>逐日覆盖</h2><div class='wrap'><table><thead><tr><th>本地日期</th><th>前台时长</th><th>启动次数</th><th>未归属</th><th>已知缺口</th><th>状态</th></tr></thead><tbody>");
            foreach (var d in r.Days)
            {
                t.Append(d.Observed && !d.Partial ? "<tr>" : "<tr class='partial'>").Append("<td>").Append(Info.Day(d.Date)).Append("</td><td>").Append(d.Observed ? Clock(d.Millis) : "—")
                 .Append("</td><td>").Append(d.StartText).Append("</td><td>").Append(d.Observed ? Clock(d.Unknown) : "—").Append("</td><td>")
                 .Append(d.Observed || d.Missing > 0 ? Clock(d.Missing) : "—").Append("</td><td>").Append(Encode(d.State)).Append("</td></tr>");
            }
            t.Append("</tbody></table></div><p>时长列采用时、分、秒。未观察到和记录缺失不能推断为没有使用。前台记录不代表全部注意力，后台工具和没有可见输入的媒体可能少计。</p>");
            if (r.Total.StartMissing > 0)
                t.Append("<p>存在无法确认启动时间的实例，启动次数可能偏低。</p>");
            if (r.Zones.Length > 0)
                t.Append("<p>记录时区　").Append(Encode(string.Join("，", r.Zones))).Append("</p>");
            t.Append("<footer>生成于 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("　　仅含本机当前账户的聚合信息，请留意应用名称的隐私。</footer></body></html>");
            return t.ToString();
        }
    }
}
