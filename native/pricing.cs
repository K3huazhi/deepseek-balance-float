// DeepSeek 余额悬浮窗 · 峰谷价格（价格来自官网文档；节假日来自内置的国务院放假安排）
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Dsb
{
    internal sealed class ModelPrice
    {
        public double HitOff, HitPeak;      // 元 / 百万 tokens（输入·缓存命中）
        public double MissOff, MissPeak;    // 输入·缓存未命中
        public double OutOff, OutPeak;      // 输出
    }

    internal sealed class PriceBoard
    {
        public ModelPrice Flash = new ModelPrice();   // deepseek-flash
        public ModelPrice Pro = new ModelPrice();     // deepseek-v4-pro
        public string Fetched = "";
        public bool Valid;
    }

    internal enum DayKind { Workday, Weekend, Holiday, Makeup }

    internal sealed class DayInfo
    {
        public string Date = "";
        public DayKind Kind = DayKind.Workday;
        public string Name = "";
    }

    internal static class Pricing
    {
        public const string PageUrl = "https://api-docs.deepseek.com/zh-cn/quick_start/pricing/";

        // ---------------------------------------------------------------- 放假安排
        // 来源：国务院办公厅关于 2026 / 2027 年部分节假日安排的通知（gov.cn），
        // 数据整理自 NateScarlet/holiday-cn。年份格式 yyyy-MM-dd|名称。
        // 更新方式：次年安排公布后，把新一年的日期补进来重新编译即可。
        private static readonly string[] OffDays =
        {
            "2026-01-01|元旦",
            "2026-01-02|元旦",
            "2026-01-03|元旦",
            "2026-02-15|春节",
            "2026-02-16|春节",
            "2026-02-17|春节",
            "2026-02-18|春节",
            "2026-02-19|春节",
            "2026-02-20|春节",
            "2026-02-21|春节",
            "2026-02-22|春节",
            "2026-02-23|春节",
            "2026-04-04|清明节",
            "2026-04-05|清明节",
            "2026-04-06|清明节",
            "2026-05-01|劳动节",
            "2026-05-02|劳动节",
            "2026-05-03|劳动节",
            "2026-05-04|劳动节",
            "2026-05-05|劳动节",
            "2026-06-19|端午节",
            "2026-06-20|端午节",
            "2026-06-21|端午节",
            "2026-09-25|中秋节",
            "2026-09-26|中秋节",
            "2026-09-27|中秋节",
            "2026-10-01|国庆节",
            "2026-10-02|国庆节",
            "2026-10-03|国庆节",
            "2026-10-04|国庆节",
            "2026-10-05|国庆节",
            "2026-10-06|国庆节",
            "2026-10-07|国庆节",
            "2027-01-01|元旦",
            "2027-01-02|元旦",
            "2027-01-03|元旦",
            "2027-02-05|春节",
            "2027-02-06|春节",
            "2027-02-07|春节",
            "2027-02-08|春节",
            "2027-02-09|春节",
            "2027-02-10|春节",
            "2027-02-11|春节",
            "2027-02-12|春节",
            "2027-02-13|春节",
            "2027-04-03|清明节",
            "2027-04-04|清明节",
            "2027-04-05|清明节",
            "2027-05-01|劳动节",
            "2027-05-02|劳动节",
            "2027-05-03|劳动节",
            "2027-05-04|劳动节",
            "2027-05-05|劳动节",
            "2027-06-09|端午节",
            "2027-09-15|中秋节",
            "2027-10-01|国庆节",
            "2027-10-02|国庆节",
            "2027-10-03|国庆节",
            "2027-10-04|国庆节",
            "2027-10-05|国庆节",
            "2027-10-06|国庆节",
            "2027-10-07|国庆节"
        };

        private static readonly string[] MakeupDays =
        {
            "2026-01-04|元旦",
            "2026-02-14|春节",
            "2026-02-28|春节",
            "2026-05-09|劳动节",
            "2026-09-20|国庆节",
            "2026-10-10|国庆节",
            "2027-01-31|春节",
            "2027-02-14|春节",
            "2027-05-08|劳动节",
            "2027-09-26|国庆节",
            "2027-10-09|国庆节"
        };

        private static readonly Dictionary<string, string> OffMap = BuildMap(OffDays);
        private static readonly Dictionary<string, string> MakeupMap = BuildMap(MakeupDays);
        private static readonly int[] KnownYears = { 2026, 2027 };

        private static Dictionary<string, string> BuildMap(string[] arr)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (string s in arr)
            {
                int p = s.IndexOf('|');
                if (p > 0) d[s.Substring(0, p)] = s.Substring(p + 1);
            }
            return d;
        }

        /// <summary>是否内置了这一年的放假安排（没有时只能按星期推断）。</summary>
        public static bool KnowsYear(int year)
        {
            return Array.IndexOf(KnownYears, year) >= 0;
        }

        /// <summary>按北京时间（UTC+8）判断今天是什么日子。</summary>
        public static DayInfo DayOf(DateTime beijing)
        {
            string d = beijing.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            DayInfo info = new DayInfo();
            info.Date = d;
            string name;
            if (OffMap.TryGetValue(d, out name))
            {
                info.Kind = DayKind.Holiday;
                info.Name = name;
                return info;
            }
            if (MakeupMap.TryGetValue(d, out name))
            {
                info.Kind = DayKind.Makeup;
                info.Name = name;
                return info;
            }
            if (beijing.DayOfWeek == DayOfWeek.Saturday || beijing.DayOfWeek == DayOfWeek.Sunday)
            {
                info.Kind = DayKind.Weekend;
                info.Name = "周末";
                return info;
            }
            info.Kind = DayKind.Workday;
            info.Name = "工作日";
            return info;
        }

        public static bool IsWorkday(DayInfo d)
        {
            return d.Kind == DayKind.Workday || d.Kind == DayKind.Makeup;
        }

        /// <summary>峰时 = 工作日（含调休补班）的 9:00–12:00、14:00–18:00（北京时间）；其余为空闲。</summary>
        public static bool IsPeak(DayInfo d, DateTime beijing)
        {
            if (!IsWorkday(d)) return false;
            int m = beijing.Hour * 60 + beijing.Minute;
            return (m >= 9 * 60 && m < 12 * 60) || (m >= 14 * 60 && m < 18 * 60);
        }

        public static string WeekName(DateTime bj)
        {
            switch (bj.DayOfWeek)
            {
                case DayOfWeek.Monday: return "周一";
                case DayOfWeek.Tuesday: return "周二";
                case DayOfWeek.Wednesday: return "周三";
                case DayOfWeek.Thursday: return "周四";
                case DayOfWeek.Friday: return "周五";
                case DayOfWeek.Saturday: return "周六";
                default: return "周日";
            }
        }

        /// <summary>例如「周一 · 工作日」「周四 · 国庆节」「周日 · 调休补班」。</summary>
        public static string DayLabel(DayInfo d, DateTime bj)
        {
            string label = WeekName(bj) + " · ";
            switch (d.Kind)
            {
                case DayKind.Holiday: label += d.Name + "（法定节假日）"; break;
                case DayKind.Makeup: label += d.Name + "调休补班（工作日）"; break;
                case DayKind.Weekend: label += "周末"; break;
                default: label += "工作日"; break;
            }
            return label;
        }

        // ---------------------------------------------------------------- 价格
        public static string Money(double v)
        {
            if (Math.Abs(v - Math.Round(v)) < 0.0001)
                return "¥" + ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return "¥" + v.ToString("0.##", CultureInfo.InvariantCulture);
        }

        /// <summary>抓取官网「模型 & 价格」页并解析（只取中文页的元价格）。</summary>
        public static PriceBoard Fetch()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(PageUrl);
            req.UserAgent = "DeepSeekBalanceFloat/2.3";
            req.Accept = "text/html";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            string html;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                html = sr.ReadToEnd();
            return Parse(html);
        }

        /// <summary>解析价格页 HTML。表结构：价格 | 输入(缓存命中) | 空闲时段 | 0.02元 | 0.15元 …</summary>
        public static PriceBoard Parse(string html)
        {
            PriceBoard b = new PriceBoard();
            Match tm = Regex.Match(html ?? "", "<table[^>]*>(.*?)</table>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (!tm.Success) throw new FormatException("没有找到价格表");
            string table = tm.Groups[1].Value;
            MatchCollection rows = Regex.Matches(table, "<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            string metric = null;
            foreach (Match rm in rows)
            {
                List<string> cells = new List<string>();
                foreach (Match cm in Regex.Matches(rm.Groups[1].Value, "<t[dh][^>]*>(.*?)</t[dh]>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
                {
                    string txt = Regex.Replace(cm.Groups[1].Value, "<[^>]+>", " ");
                    txt = WebUtility.HtmlDecode(txt);
                    txt = Regex.Replace(txt, "\\s+", " ").Trim();
                    cells.Add(txt);
                }
                if (cells.Count == 0) continue;
                string joined = string.Join(" ", cells.ToArray());
                if (joined.IndexOf("缓存未命中", StringComparison.Ordinal) >= 0) metric = "miss";
                else if (joined.IndexOf("缓存命中", StringComparison.Ordinal) >= 0) metric = "hit";
                else if (joined.IndexOf("tokens输出", StringComparison.Ordinal) >= 0) metric = "out";
                bool off = joined.IndexOf("空闲时段", StringComparison.Ordinal) >= 0;
                bool peak = joined.IndexOf("高峰时段", StringComparison.Ordinal) >= 0;
                if (!off && !peak) continue;
                if (metric == null) continue;
                List<double> vals = new List<double>();
                foreach (string c in cells)
                {
                    Match vm = Regex.Match(c, "([0-9]+(?:\\.[0-9]+)?)\\s*元");
                    if (vm.Success)
                    {
                        double v;
                        if (double.TryParse(vm.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) vals.Add(v);
                    }
                }
                if (vals.Count < 2) continue;
                ModelPrice f = b.Flash, p = b.Pro;
                if (metric == "hit")
                {
                    if (off) { f.HitOff = vals[0]; p.HitOff = vals[1]; }
                    else { f.HitPeak = vals[0]; p.HitPeak = vals[1]; }
                }
                else if (metric == "miss")
                {
                    if (off) { f.MissOff = vals[0]; p.MissOff = vals[1]; }
                    else { f.MissPeak = vals[0]; p.MissPeak = vals[1]; }
                }
                else
                {
                    if (off) { f.OutOff = vals[0]; p.OutOff = vals[1]; }
                    else { f.OutPeak = vals[0]; p.OutPeak = vals[1]; }
                }
            }
            b.Valid = b.Flash.MissOff > 0 && b.Flash.MissPeak > 0
                      && b.Flash.OutOff > 0 && b.Flash.OutPeak > 0
                      && b.Pro.MissOff > 0 && b.Pro.MissPeak > 0
                      && b.Pro.OutOff > 0 && b.Pro.OutPeak > 0
                      && b.Flash.HitOff > 0 && b.Flash.HitPeak > 0
                      && b.Pro.HitOff > 0 && b.Pro.HitPeak > 0;
            if (!b.Valid) throw new FormatException("价格表解析不完整");
            b.Fetched = DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            return b;
        }

        // ---------------------------------------------------------------- 存储
        public static PriceBoard Load(Store store)
        {
            try
            {
                string raw = store.Get("pricing", "");
                if (string.IsNullOrEmpty(raw)) return null;
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> root = js.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null) return null;
                PriceBoard b = new PriceBoard();
                object o;
                if (root.TryGetValue("f", out o)) Fill(b.Flash, ToDoubles(o));
                if (root.TryGetValue("p", out o)) Fill(b.Pro, ToDoubles(o));
                if (root.TryGetValue("t", out o) && o != null) b.Fetched = Convert.ToString(o);
                b.Valid = b.Flash.MissOff > 0 && b.Flash.MissPeak > 0 && b.Flash.OutOff > 0 && b.Flash.OutPeak > 0;
                return b;
            }
            catch { return null; }
        }

        public static void Save(Store store, PriceBoard b)
        {
            try
            {
                if (b == null || !b.Valid) return;
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["f"] = Take(b.Flash);
                root["p"] = Take(b.Pro);
                root["t"] = b.Fetched;
                JavaScriptSerializer js = new JavaScriptSerializer();
                store.Set("pricing", js.Serialize(root));
            }
            catch { }
        }

        private static double[] Take(ModelPrice m)
        {
            return new double[] { m.HitOff, m.HitPeak, m.MissOff, m.MissPeak, m.OutOff, m.OutPeak };
        }

        private static void Fill(ModelPrice m, double[] a)
        {
            if (a == null || a.Length < 6) return;
            m.HitOff = a[0]; m.HitPeak = a[1];
            m.MissOff = a[2]; m.MissPeak = a[3];
            m.OutOff = a[4]; m.OutPeak = a[5];
        }

        private static double[] ToDoubles(object o)
        {
            List<double> list = new List<double>();
            System.Collections.IEnumerable en = o as System.Collections.IEnumerable;
            if (en != null)
                foreach (object x in en)
                {
                    double v;
                    if (double.TryParse(Convert.ToString(x, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v))
                        list.Add(v);
                }
            return list.ToArray();
        }
    }
}
