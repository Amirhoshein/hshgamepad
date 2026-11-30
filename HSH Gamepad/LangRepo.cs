// HSH Gamepad | Telegram: @HSHGamepad
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GamepadServer;

/// <summary>
/// زبان‌های اضافه‌ای که تو مخزن گیت‌هاب هستن: لیستشون رو میگیره (برای نمایش خاکستری تو پنجره‌ی Language) و فایل هر کدوم رو دانلود میکنه.
/// لیست اول از API گیت‌هاب (پوشه‌ی lang) خونده میشه؛ اگه نشد از صفحه‌ی همون پوشه.
/// </summary>
public static class LangRepo
{
    private const string ApiUrl = "https://api.github.com/repos/Amirhoshein/hshgamepad/contents/HSH%20Gamepad/lang";
    private const string TreeUrl = "https://github.com/Amirhoshein/hshgamepad/tree/main/HSH%20Gamepad/lang";
    private const string RawBase = "https://raw.githubusercontent.com/Amirhoshein/hshgamepad/main/HSH%20Gamepad/lang/";
    private const int MaxBytes = 2 * 1024 * 1024;       // فایل زبان خیلی کوچیکه؛ بزرگ‌تر از این یعنی چیز دیگه‌ای هست

    private const string CodePat = "[A-Za-z]{2,3}(?:[_-][A-Za-z0-9]{2,8})?";
    private static readonly Regex ApiRx = new Regex("\"name\"\\s*:\\s*\"(" + CodePat + ")\\.json\"", RegexOptions.IgnoreCase);
    private static readonly Regex PageRx = new Regex("lang/(" + CodePat + ")\\.json", RegexOptions.IgnoreCase);

    private static HttpClient? _http;

    private static HttpClient Http()
    {
        var h = _http;
        if (h != null) return h;
#if NETFRAMEWORK
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }      // TLS 1.2 (گیت‌هاب TLS قدیمی قبول نمیکنه)
#endif
        h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("HSHGamepad");       // API گیت‌هاب بدون User-Agent رد میکنه
        _http = h;
        return h;
    }

    private static async Task<string> GetString(string url)
    {
        using (var resp = await Http().GetAsync(url))
        {
            resp.EnsureSuccessStatusCode();
            return await resp.Content.ReadAsStringAsync();
        }
    }

    /// <summary>همه‌ی زبان‌های مخزن (فقط اسم فایل/کد؛ اسم نمایشی از روی کد ساخته میشه). اگه هیچ‌کدوم از دو روش جواب نده، خطا میده.</summary>
    public static async Task<List<LangInfo>> ListAsync()
    {
        var codes = new List<string>();
        try
        {
            string json = await GetString(ApiUrl);
            foreach (Match m in ApiRx.Matches(json)) AddCode(codes, m.Groups[1].Value);
        }
        catch { }
        if (codes.Count == 0)
        {
            string html = await GetString(TreeUrl);     // API جواب نداد (مثلاً محدودیت تعداد درخواست): خود صفحه‌ی پوشه
            html = Uri.UnescapeDataString(html);
            foreach (Match m in PageRx.Matches(html)) AddCode(codes, m.Groups[1].Value);
        }
        var list = new List<LangInfo>();
        foreach (var c in codes) list.Add(Describe(c));
        list.Sort((a, b) => string.Compare(a.English.Length > 0 ? a.English : a.Name, b.English.Length > 0 ? b.English : b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private static void AddCode(List<string> codes, string code)
    {
        foreach (var c in codes) if (c.Equals(code, StringComparison.OrdinalIgnoreCase)) return;
        codes.Add(code);
    }

    /// <summary>اسم زبان رو (قبل از دانلود) از روی کد فایل میسازه؛ مثلاً fr => Français / French</summary>
    private static LangInfo Describe(string code)
    {
        var info = new LangInfo { Code = code, Remote = true, RemoteFile = code + ".json" };
        try
        {
            var ci = CultureInfo.GetCultureInfo(code.Replace('_', '-'));
            if (!ci.EnglishName.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) && ci.EnglishName.Length > 0)
            {
                info.English = ci.EnglishName;
                info.Name = ci.NativeName;
                info.Rtl = ci.TextInfo.IsRightToLeft;
            }
        }
        catch { }
        if (info.Name.Length == 0) info.Name = code.ToUpperInvariant();
        return info;
    }

    /// <summary>
    /// متن فایل زبان رو از گیت‌هاب میگیره (اعتبارسنجی ساختارش بعداً با L.Import انجام میشه).
    /// progress: درصد پیشرفت (0 تا 100) رو میده؛ اگه حجم فایل معلوم نباشه -1 میده (یعنی «در حال دانلود» بدون درصد).
    /// </summary>
    public static async Task<string> DownloadAsync(string file, Action<int>? progress = null)
    {
        using (var resp = await Http().GetAsync(RawBase + Uri.EscapeDataString(file), HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            if (total > MaxBytes) throw new InvalidOperationException("too large");
            progress?.Invoke(total > 0 ? 0 : -1);
            using (var stream = await resp.Content.ReadAsStreamAsync())
            using (var ms = new System.IO.MemoryStream())
            {
                var buf = new byte[16384];
                long got = 0;
                int last = -1;
                int n;
                while ((n = await stream.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    got += n;
                    if (got > MaxBytes) throw new InvalidOperationException("too large");
                    ms.Write(buf, 0, n);
                    if (total > 0)
                    {
                        int pct = (int)(got * 100 / total);
                        if (pct != last) { last = pct; progress?.Invoke(pct); }
                    }
                }
                string text = new UTF8Encoding(false).GetString(ms.ToArray());
                return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
            }
        }
    }
}
