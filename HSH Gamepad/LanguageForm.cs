// HSH Gamepad | Telegram: @HSHGamepad
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GamepadServer;

/// <summary>پنجره‌ی انتخاب زبان: لیست زبان‌های پوشه‌ی lang (هر کدوم یه کارت) + Import / Export / باز کردن پوشه. همه‌ی متن‌هاش از json زبان میاد.</summary>
internal sealed class LanguageForm : Form
{
    private static readonly Color cBg = Color.FromArgb(18, 21, 29);
    private static readonly Color cPanel = Color.FromArgb(27, 32, 48);
    private static readonly Color cCell = Color.FromArgb(24, 28, 41);
    private static readonly Color cFg = Color.FromArgb(230, 233, 242);
    private static readonly Color cMuted = Color.FromArgb(141, 151, 179);
    private static readonly Color cAccent = Color.FromArgb(91, 146, 255);
    private static readonly Color cGrid = Color.FromArgb(43, 50, 71);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    private const int EM_SETCUEBANNER = 0x1501;

    private readonly float _k;
    private readonly AppSettings _settings;
    private readonly Label _title;
    private readonly Label _hint;
    private readonly Label _path;
    private readonly LangList _list;
    private readonly TextBox _search;      // نوار جستجو بالای لیست
    private readonly Button _import;
    private readonly Button _export;
    private readonly Button _folder;
    private readonly Action _onLangChanged;
    private readonly Panel _head;
    private readonly Font _hintFont = new Font("Segoe UI", 9f);
    private readonly int _baseHeight;
    private List<LangInfo> _remote = new List<LangInfo>();      // زبان‌های گیت‌هاب
    private int _remoteState;                                   // 0 = پیامی نیست، 1 = در حال گرفتن لیست، 2 = خطا
    private bool _remoteLoading, _closed;
    private readonly HashSet<string> _busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // زبان‌هایی که در حال دانلودن

    private int S(int px) { return (int)Math.Round(px * _k); }

    public LanguageForm(float k, Icon? icon, AppSettings settings)
    {
        _k = k;
        _settings = settings;

        if (icon != null) Icon = icon;
        BackColor = cPanel;
        ForeColor = cFg;
        Font = new Font("Segoe UI", 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(460), S(480));
        _baseHeight = ClientSize.Height;
        AllowDrop = true;       // فایل json زبان رو بندازی روی پنجره، اضافه میشه
        DragEnter += (_, e) => { e.Effect = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; };
        DragDrop += (_, e) => { var f = DroppedFiles(e); if (f.Length > 0) ImportFiles(f); };

        // ---------- بالا ----------
        var head = new Panel { Dock = DockStyle.Top, Height = S(104), BackColor = cPanel };
        _head = head;
        _title = new Label
        {
            AutoSize = false,
            Left = S(20),
            Top = S(14),
            Width = S(420),
            Height = S(30),
            ForeColor = cFg,
            Font = new Font("Segoe UI Semibold", 15f),
        };
        _hint = new Label
        {
            AutoSize = false,
            Left = S(20),
            Top = S(48),
            Width = S(420),
            Height = S(36),
            ForeColor = cMuted,
            Font = _hintFont,
        };
        _path = new Label
        {
            AutoSize = false,
            Left = S(20),
            Top = S(84),
            Width = S(420),
            Height = S(16),
            ForeColor = Color.FromArgb(94, 104, 135),
            Font = new Font("Consolas", 8f),
            RightToLeft = RightToLeft.No,
            AutoEllipsis = true,
            Text = L.Dir,
        };
        head.Controls.AddRange(new Control[] { _title, _hint, _path });
        Fit.Auto(_title, false, 10f);

        // ---------- پایین: دکمه‌ها ----------
        var foot = new Panel { Dock = DockStyle.Bottom, Height = S(68), BackColor = cPanel };
        int bw = S(120), bh = S(36), gap = S(10), by = S(16);
        _import = MakeButton(S(20), by, bw, bh);
        _export = MakeButton(S(20) + bw + gap, by, bw, bh);
        _folder = MakeButton(S(20) + 2 * (bw + gap), by, bw, bh);
        _import.Click += (_, _) => DoImport();
        _export.Click += (_, _) => DoExport();
        _folder.Click += (_, _) => L.OpenFolder();
        foot.Controls.AddRange(new Control[] { _import, _export, _folder });

        // ---------- وسط: لیست زبان‌ها ----------
        var mid = new Panel { Dock = DockStyle.Fill, BackColor = cPanel, Padding = new Padding(S(20), S(4), S(20), S(8)) };
        _list = new LangList(_k) { Dock = DockStyle.Fill, AllowDrop = true };
        _list.DragEnter += (_, e) => { e.Effect = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; };
        _list.DragDrop += (_, e) => { var f = DroppedFiles(e); if (f.Length > 0) ImportFiles(f); };
        _list.Picked += info => Pick(info);
        _list.DownloadRequested += DownloadLang;
        _list.RetryRequested += LoadRemote;
        mid.Controls.Add(_list);

        // نوار جستجو: روی اسم محلی، اسم انگلیسی و کد زبان فیلتر میکنه
        var searchHost = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = cPanel, Padding = new Padding(0, S(2), 0, S(8)) };
        _search = new TextBox
        {
            Dock = DockStyle.Top,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = cCell,
            ForeColor = cFg,
            Font = new Font("Segoe UI", 10f),
            MaxLength = 40,
        };
        _search.TextChanged += (_, _) => RefreshItems();
        _search.HandleCreated += (_, _) => SetCue();
        searchHost.Controls.Add(_search);
        mid.Controls.Add(searchHost);

        Controls.Add(mid);      // اول Fill بعد لبه‌ها
        Controls.Add(foot);
        Controls.Add(head);

        Relabel();

        _onLangChanged = () =>
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(Relabel)); }
            catch { }
        };
        L.Changed += _onLangChanged;
        FormClosed += (_, _) => { _closed = true; L.Changed -= _onLangChanged; };
        Shown += (_, _) => LoadRemote();
    }

    private Button MakeButton(int left, int top, int w, int h)
    {
        var b = new Button { Left = left, Top = top, Width = w, Height = h, TabStop = false, Font = new Font("Segoe UI Semibold", 9.5f), RightToLeft = RightToLeft.No };
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderColor = cAccent;
        b.FlatAppearance.BorderSize = 1;
        b.UseVisualStyleBackColor = false;
        b.BackColor = cCell;
        b.ForeColor = cFg;
        b.Cursor = Cursors.Hand;
        return Fit.Auto(b);
    }

    /// <summary>همه‌ی متن‌ها رو از زبان فعلی دوباره میذاره</summary>
    private void Relabel()
    {
        Text = L.T("lang.title");
        _title.Text = L.T("lang.title");
        _hint.Text = L.T("lang.hint");
        var rtl = L.Rtl ? RightToLeft.Yes : RightToLeft.No;
        _hint.RightToLeft = rtl;
        _title.RightToLeft = rtl;
        _import.Text = L.T("lang.import");
        _export.Text = L.T("lang.export");
        _folder.Text = L.T("lang.folder");
        _search.RightToLeft = rtl;
        SetCue();
        LayoutHint();
        RefreshItems();
    }

    /// <summary>متن راهنمای خاکستری داخل نوار جستجو (وقتی خالیه)</summary>
    private void SetCue()
    {
        try { if (_search.IsHandleCreated) SendMessage(_search.Handle, EM_SETCUEBANNER, IntPtr.Zero, L.T("lang.search")); }
        catch { }
    }

    private static bool Matches(LangInfo i, string q)
    {
        return i.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
            || i.English.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
            || i.Code.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void LayoutHint()
    {
        int maxH = S(86);
        var oldFont = _hint.Font;
        var font = Fit.Shrink(_hint.Text, _hintFont, _hint.Width, maxH, true, 7.5f);
        _hint.Font = font;
        if (!ReferenceEquals(oldFont, _hintFont) && !ReferenceEquals(oldFont, font)) oldFont.Dispose();
        _hint.Height = Math.Min(maxH, Fit.TextHeight(_hint.Text, font, _hint.Width) + S(2));
        _path.Top = _hint.Bottom + S(2);
        int headH = _path.Bottom + S(6);
        int grow = Math.Max(0, headH - S(104));
        _head.Height = Math.Max(S(104), headH);
        ClientSize = new Size(ClientSize.Width, _baseHeight + grow);
    }

    /// <summary>زبان‌های نصب‌شده + (خاکستری) زبان‌های گیت‌هاب که هنوز نصب نیستن</summary>
    private void RefreshItems()
    {
        var inst = L.Languages();
        var items = new List<LangInfo>(inst);
        foreach (var r in _remote)
            if (!inst.Any(i => i.Code.Equals(r.Code, StringComparison.OrdinalIgnoreCase))) items.Add(r);
        string q = (_search.Text ?? "").Trim();
        if (q.Length > 0) items = items.Where(i => Matches(i, q)).ToList();
        _list.SetItems(items, L.Code);
        string status = _remoteState == 1 ? L.T("lang.loadingList") : _remoteState == 2 ? L.T("lang.listFail") : "";
        if (status.Length == 0 && q.Length > 0 && items.Count == 0) status = L.T("lang.noResults");
        _list.SetStatus(status, _remoteState == 2);
    }

    private async void LoadRemote()
    {
        if (_remoteLoading) return;
        _remoteLoading = true; _remoteState = 1;
        RefreshItems();
        try
        {
            var list = await LangRepo.ListAsync();
            if (_closed) return;
            _remote = list; _remoteState = 0;
        }
        catch
        {
            if (_closed) return;
            _remoteState = 2;
        }
        finally { _remoteLoading = false; }
        RefreshItems();
    }

    private async void DownloadLang(LangInfo info)
    {
        if (!_busy.Add(info.Code)) return;
        _list.SetBusy(_busy);
        string? tmp = null;
        try
        {
            // درصد پیشرفت روی دکمه‌ی همین زبان (بعد از await به ترد UI برمیگردیم)
            string code = info.Code;
            string text = await LangRepo.DownloadAsync(info.RemoteFile, p => _list.SetProgress(code, p));
            if (_closed) return;
            tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hsh-lang-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            LangInfo got;
            ImportResult r = L.Import(tmp, false, out got);       // ساختار فایل (meta + strings) همون‌جا چک میشه
            if (r == ImportResult.Exists && Msg(L.F("lang.importExists", got.Name), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                r = L.Import(tmp, true, out got);
            if (r != ImportResult.Ok && r != ImportResult.Exists)
                Msg(info.RemoteFile + "\n\n" + L.T(r == ImportResult.Invalid ? "lang.importBad" : "lang.importFail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch
        {
            if (!_closed) Msg(info.RemoteFile + "\n\n" + L.T("lang.downloadFail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy.Remove(info.Code);
            _list.SetProgress(info.Code, -2);       // -2 = تمام شد؛ درصد پاک میشه
            try { if (tmp != null) File.Delete(tmp); } catch { }
        }
        if (_closed) return;
        _list.SetBusy(_busy);
        RefreshItems();     // دانلود شد: ردیف از خاکستری درمیاد و مثل بقیه قابل انتخابه
    }

    private void Pick(LangInfo info)
    {
        if (info.Code.Equals(L.Code, StringComparison.OrdinalIgnoreCase)) return;
        _settings.Language = info.Code;
        _settings.Save();
        L.Select(info.Code);        // L.Changed -> همه‌ی پنجره‌ها متن‌هاشون رو عوض میکنن
    }

    private DialogResult Msg(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        MessageBoxOptions opt = L.Rtl ? (MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) : default(MessageBoxOptions);
        return MessageBox.Show(this, text, L.T("lang.title"), buttons, icon, MessageBoxDefaultButton.Button1, opt);
    }

    private void DoImport()
    {
        using (var dlg = new OpenFileDialog())
        {
            dlg.Filter = "JSON (*.json)|*.json|*.*|*.*";
            dlg.Title = L.T("lang.import");
            dlg.Multiselect = true;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            ImportFiles(dlg.FileNames);
        }
    }

    /// <summary>هر فایل json با هر اسمی (anything.json) قبول میشه، به شرطی که ساختارش (meta + strings) درست باشه</summary>
    private void ImportFiles(string[] files)
    {
        var added = new List<string>();
        foreach (var file in files)
        {
            LangInfo info;
            ImportResult r = L.Import(file, false, out info);
            if (r == ImportResult.Exists)
            {
                if (Msg(L.F("lang.importExists", info.Name), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) continue;
                r = L.Import(file, true, out info);
            }
            if (r == ImportResult.Ok) added.Add(info.Name);
            else
            {
                string name = System.IO.Path.GetFileName(file);
                Msg(name + "\n\n" + L.T(r == ImportResult.Invalid ? "lang.importBad" : "lang.importFail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        if (added.Count > 0)
        {
            RefreshItems();
            Msg(L.F("lang.importOk", string.Join(", ", added.ToArray())), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private static string[] DroppedFiles(DragEventArgs e)
    {
        try
        {
            var data = e.Data;
            if (data != null && data.GetDataPresent(DataFormats.FileDrop))
            {
                var arr = data.GetData(DataFormats.FileDrop) as string[];
                if (arr != null) return arr;
            }
        }
        catch { }
        return new string[0];
    }

    private void DoExport()
    {
        LangInfo? sel = _list.Selected;
        string code = sel != null ? sel.Code : L.Code;
        using (var dlg = new SaveFileDialog())
        {
            dlg.Filter = "JSON (*.json)|*.json";
            dlg.Title = L.T("lang.export");
            dlg.FileName = code + ".json";
            dlg.DefaultExt = "json";
            dlg.OverwritePrompt = true;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            if (L.Export(code, dlg.FileName)) Msg(L.T("lang.exportOk"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            else Msg(L.T("lang.exportFail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hintFont.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int on = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4);
            int cap = cBg.R | (cBg.G << 8) | (cBg.B << 16);
            DwmSetWindowAttribute(Handle, 35, ref cap, 4);
        }
        catch { }
    }

    /// <summary>لیست کارتی زبان‌ها (خودِ ویندوز لیستی با این ظاهر نداره)</summary>
    private sealed class LangList : Control
    {
        private readonly float _k;
        private readonly Font _nameFont = new Font("Segoe UI Semibold", 12f);
        private readonly Font _subFont = new Font("Segoe UI", 8.5f);
        private readonly Font _badgeFont = new Font("Segoe UI Semibold", 8f);
        private readonly ToolTip _tip = new ToolTip();
        private static readonly Color cWarn = Color.FromArgb(240, 180, 70);
        private List<LangInfo> _items = new List<LangInfo>();
        private string _active = "";
        private int _hover = -1;
        private int _sel = -1;
        private int _scroll;
        private static readonly Color cDim = Color.FromArgb(94, 104, 135);
        private HashSet<string> _busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _progress = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private string _status = "";
        private bool _statusClick;

        public event Action<LangInfo>? Picked;
        public event Action<LangInfo>? DownloadRequested;
        public event Action? RetryRequested;

        public LangList(float k)
        {
            _k = k;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = cPanel;
            TabStop = false;
        }

        private int S(int px) { return (int)Math.Round(px * _k); }
        private int RowH { get { return S(58); } }
        private int RowCount { get { return _items.Count + (string.IsNullOrEmpty(_status) ? 0 : 1); } }
        private Rectangle RowRect(int i) { return new Rectangle(0, i * RowH - _scroll, Width - 1, RowH - S(8)); }

        /// <summary>دکمه‌ی دانلود سمت راست ردیف‌های خاکستری</summary>
        private Rectangle DlRect(Rectangle row, bool busy)
        {
            // وقتی در حال دانلوده، عرض دکمه ثابته (به اندازه‌ی «100%») تا با رسیدن درصد ها تکون نخوره
            var sz = TextRenderer.MeasureText(busy ? "100%" : L.T("lang.download"), _badgeFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            int w = sz.Width + S(28), h = S(28);
            return new Rectangle(row.Right - S(14) - w, row.Top + (row.Height - h) / 2, w, h);
        }

        private bool StatusHit(Point p)
        {
            return !string.IsNullOrEmpty(_status) && p.Y >= 0 && (p.Y + _scroll) / RowH == _items.Count;
        }

        public void SetBusy(HashSet<string> busy)
        {
            _busy = new HashSet<string>(busy, StringComparer.OrdinalIgnoreCase);
            Invalidate();
        }

        /// <summary>درصد دانلود یک زبان: 0..100 = درصد، -1 = بدون درصد (حجم معلوم نیست)، -2 = تمام شد</summary>
        public void SetProgress(string code, int pct)
        {
            if (pct == -2) _progress.Remove(code);
            else _progress[code] = pct;
            Invalidate();
        }

        private string BusyText(string code)
        {
            int p;
            if (_progress.TryGetValue(code, out p) && p >= 0) return p.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
            return "\u2026";
        }

        /// <summary>پیام ته لیست (در حال گرفتن لیست / خطا)؛ clickable = با کلیک دوباره تلاش میکنه</summary>
        public void SetStatus(string text, bool clickable)
        {
            _status = text ?? "";
            _statusClick = clickable && _status.Length > 0;
            ClampScroll();
            Invalidate();
        }

        public LangInfo? Selected
        {
            get { return (_sel >= 0 && _sel < _items.Count) ? _items[_sel] : null; }
        }

        public void SetItems(List<LangInfo> items, string active)
        {
            string? keep = Selected != null ? Selected.Code : null;
            _items = items;
            _active = active;
            _sel = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (keep != null && _items[i].Code.Equals(keep, StringComparison.OrdinalIgnoreCase)) _sel = i;
            }
            if (_sel < 0)
            {
                for (int i = 0; i < _items.Count; i++)
                    if (_items[i].Code.Equals(active, StringComparison.OrdinalIgnoreCase)) _sel = i;
            }
            ClampScroll();
            Invalidate();
        }

        private void ClampScroll()
        {
            int max = Math.Max(0, RowCount * RowH - Height);
            if (_scroll > max) _scroll = max;
            if (_scroll < 0) _scroll = 0;
        }

        private int HitTest(Point p)
        {
            int idx = (p.Y + _scroll) / RowH;
            if (p.Y < 0 || idx < 0 || idx >= _items.Count) return -1;
            return idx;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(cPanel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int rh = RowH, gapY = S(8), rad = S(10), pad = S(14), dot = S(20);
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

            for (int i = 0; i < _items.Count; i++)
            {
                var info = _items[i];
                var r = new Rectangle(0, i * rh - _scroll, Width - 1, rh - gapY);
                if (r.Bottom < 0 || r.Top > Height) continue;
                bool active = info.Code.Equals(_active, StringComparison.OrdinalIgnoreCase);

                bool remote = info.Remote;
                Color fill = remote ? Color.FromArgb(21, 25, 36) : i == _hover ? Color.FromArgb(33, 40, 60) : cCell;
                Color border = remote ? Color.FromArgb(34, 40, 58) : active ? cAccent : cGrid;
                using (var path = RoundRect(r, rad))
                {
                    using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                    using (var pen = new Pen(border, active ? 1.8f : 1f)) g.DrawPath(pen, path);
                }

                // دایره‌ی انتخاب (پر = زبان فعلی)
                int cy = r.Top + r.Height / 2;
                var circle = new Rectangle(r.Left + pad, cy - dot / 2, dot, dot);
                using (var pen = new Pen(remote ? cDim : active ? cAccent : cMuted, 2f)) g.DrawEllipse(pen, circle);
                if (active)
                {
                    int inner = dot - S(10);
                    using (var br = new SolidBrush(cAccent))
                        g.FillEllipse(br, circle.Left + (dot - inner) / 2, circle.Top + (dot - inner) / 2, inner, inner);
                }

                // برچسب RTL / LTR سمت راست
                Rectangle brect;
                if (remote)
                {
                    // زبان فقط تو گیت‌هابه: به‌جای برچسب RTL/LTR دکمه‌ی دانلود
                    bool busy = _busy.Contains(info.Code);
                    brect = DlRect(r, busy);
                    using (var dp = RoundRect(brect, S(7)))
                    {
                        using (var br = new SolidBrush(Color.FromArgb(28, 36, 58))) g.FillPath(br, dp);
                        using (var pen = new Pen(busy ? cGrid : cAccent, 1f)) g.DrawPath(pen, dp);
                    }
                    TextRenderer.DrawText(g, busy ? BusyText(info.Code) : L.T("lang.download"), _badgeFont, brect, busy ? cMuted : cAccent,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
                else
                {
                    string badge = info.Rtl ? "RTL" : "LTR";
                    var bsz = TextRenderer.MeasureText(g, badge, _badgeFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                    brect = new Rectangle(r.Right - pad - bsz.Width - S(14), cy - (bsz.Height + S(6)) / 2, bsz.Width + S(14), bsz.Height + S(6));
                    using (var bp = RoundRect(brect, S(6)))
                    using (var pen = new Pen(cGrid, 1f))
                        g.DrawPath(pen, bp);
                    TextRenderer.DrawText(g, badge, _badgeFont, brect, cMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                int textEnd = brect.Left;
                if (!info.Complete)
                {
                    string warn = "\u26A0 " + L.F("lang.incomplete", info.Missing);
                    var wsz = TextRenderer.MeasureText(g, warn, _badgeFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    int ww = Math.Min(wsz.Width + S(14), Math.Max(S(40), (brect.Left - circle.Right) / 2));
                    var wrect = new Rectangle(brect.Left - S(6) - ww, brect.Top, ww, brect.Height);
                    using (var wp = RoundRect(wrect, S(6)))
                    using (var pen = new Pen(cWarn, 1f))
                        g.DrawPath(pen, wp);
                    TextRenderer.DrawText(g, warn, _badgeFont, wrect, cWarn,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    textEnd = wrect.Left;
                }

                int tx = circle.Right + S(14);
                int tw = textEnd - tx - S(10);
                var nameRect = new Rectangle(tx, r.Top + S(7), Math.Max(10, tw), S(26));
                TextRenderer.DrawText(g, info.Name, _nameFont, nameRect, remote ? cMuted : cFg, flags);

                string sub = (info.English.Length > 0 ? info.English + "  ·  " : "") + info.Code;
                var subRect = new Rectangle(tx, r.Top + S(7) + S(26), Math.Max(10, tw), S(18));
                TextRenderer.DrawText(g, sub, _subFont, subRect, remote ? cDim : cMuted, flags);
            }

            if (!string.IsNullOrEmpty(_status))
            {
                var sr = new Rectangle(0, _items.Count * rh - _scroll, Width - 1, rh - gapY);
                TextRenderer.DrawText(g, _status, _subFont, sr, _statusClick ? cWarn : cMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        private static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            int d = rad * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            bool onBtn = h >= 0 && _items[h].Remote && DlRect(RowRect(h), _busy.Contains(_items[h].Code)).Contains(e.Location);
            Cursor = (h >= 0 && !_items[h].Remote) || onBtn || (_statusClick && StatusHit(e.Location)) ? Cursors.Hand : Cursors.Default;
            if (h != _hover)
            {
                _hover = h;
                var info = h >= 0 ? _items[h] : null;
                _tip.SetToolTip(this, info == null ? "" : info.Remote ? L.T("lang.downloadTip") : !info.Complete ? L.F("lang.incompleteTip", info.Missing) : "");
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            int h = HitTest(e.Location);
            if (h < 0)
            {
                if (_statusClick && StatusHit(e.Location)) { var rt = RetryRequested; if (rt != null) rt(); }
                return;
            }
            if (_items[h].Remote)       // خاکستری: فقط دکمه‌ی دانلودش کار میکنه
            {
                var ri = _items[h];
                if (!_busy.Contains(ri.Code) && DlRect(RowRect(h), false).Contains(e.Location)) { var dr = DownloadRequested; if (dr != null) dr(ri); }
                return;
            }
            _sel = h;
            Invalidate();
            var cb = Picked;
            if (cb != null) cb(_items[h]);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll -= e.Delta / 2;
            ClampScroll();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _nameFont.Dispose();
                _subFont.Dispose();
                _badgeFont.Dispose();
                _tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
