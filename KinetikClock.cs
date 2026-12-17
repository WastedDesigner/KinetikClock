// Kinetik Clock: a world clock desktop widget in the style of Kinetik's widget and Kinetik Calendar.
// Shows the time in any number of places, each with a small analog dial that turns dark at night.
// Copyright © 2026 Akila Sella Hennedige. GPL-3.0-or-later.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Kinetik Clock")]
[assembly: AssemblyProduct("Kinetik Clock")]
[assembly: AssemblyCopyright("Copyright © 2026 Akila Sella Hennedige")]
[assembly: AssemblyVersion("3.1.3.0")]

static class Program
{
    public const string Version = "3.1.3";
    // --demo: made-up places, nothing read from or saved to this PC. "--theme Name" picks its theme (for screenshots).
    public static bool Demo;
    public static string DemoTheme; public static int DemoStyle; public static bool DemoFull, DemoNext; // --next: a made-up next calendar event
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        Demo = args.Contains("--demo"); DemoFull = args.Contains("--full"); DemoNext = args.Contains("--next"); // --full: seconds, offsets, scale and places like a real setup
        int ti = Array.IndexOf(args, "--theme");
        if (ti >= 0 && ti + 1 < args.Length) DemoTheme = args[ti + 1];
        if (args.Contains("--light")) DemoTheme = "Signal Light";
        int shi = Array.IndexOf(args, "--shot"); // --demo --shot file.png: save the rendered card (for screenshots)
        if (shi >= 0 && shi + 1 < args.Length) Environment.SetEnvironmentVariable("KINETIK_SHOT", args[shi + 1]);
        int si = Array.IndexOf(args, "--style");
        if (si >= 0 && si + 1 < args.Length) int.TryParse(args[si + 1], out DemoStyle);
        bool created;
        using (new Mutex(true, Demo ? @"Local\KinetikClockDemo" : @"Local\KinetikClock", out created))
        {
            if (!created) return; // already running
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ToolStripManager.Renderer = KinetikSuite.Look.Current.MenuRenderer();
            Backup.KeyName = "KinetikClock"; Backup.AppTitle = "Kinetik Clock";
            if (!Demo) Backup.OfferRestore();
            var app = new ClockForm();
            // --settings opens the settings window once the app has started.
            // --tools [Page] opens the alarms and timers window; --toolshot file.png (with --demo) saves it and quits.
            int toi = Array.IndexOf(args, "--tools"), tsi = Array.IndexOf(args, "--toolshot");
            if (toi >= 0 || tsi >= 0)
            {
                string tp = toi >= 0 && toi + 1 < args.Length && !args[toi + 1].StartsWith("--") ? args[toi + 1] : null;
                EventHandler once = null; once = (s2, e2) =>
                {
                    Application.Idle -= once; app.ShowTools(tp);
                    if (tsi >= 0 && tsi + 1 < args.Length) { var t = new System.Windows.Forms.Timer { Interval = 1500 }; t.Tick += (s3, e3) => { t.Stop(); try { app.ToolsShot(args[tsi + 1]); } catch { } Application.Exit(); }; t.Start(); }
                };
                Application.Idle += once;
            }
            if (args.Contains("--settings")) { EventHandler once = null; once = (s2, e2) => { Application.Idle -= once; app.ShowSettings(); }; Application.Idle += once; }
            using (new KinetikSuite.Shutdown("KinetikClock" + (Demo ? "Demo" : ""), () => { app.Close(); Application.Exit(); }))
                Application.Run(app);
        }
        if (!Demo) Backup.AfterExit();
    }
}

// ======================================================================= Settings
class Place
{
    public string Name, Zone; // Zone is a Windows time zone id; "" means this PC's own
    public TimeZoneInfo Tz
    {
        get
        {
            if (string.IsNullOrEmpty(Zone)) return TimeZoneInfo.Local;
            try { return TimeZoneInfo.FindSystemTimeZoneById(Zone); } catch { return TimeZoneInfo.Local; }
        }
    }
}

class Settings
{
    const string KeyPath = @"Software\KinetikClock";
    public int X = int.MinValue, Y = int.MinValue, Width = 300, Scale = 100, Opacity = CommonMenu.DefaultOpacity, Layer = 0, Style = 0; // Style: 0 dials, 1 text only, 2 daylight bar, 3 orbit ring, 4 big type, 5 galaxy
    public int FocusMin = 25, ShortMin = 5, LongMin = 15, WorkStart = 9, WorkEnd = 17; // the focus timer's lengths; the meeting planner's working hours
    public bool Locked, Snap = true, Seconds, ShowOffset = true, ClickThrough, ShowNext = true;
    public bool Use24h = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains("H");
    public int SignalLook = 1; // 0 only while an older install is read: 3.0.0 moves it to the Signal theme once
    public string ThemeName = "Signal Dark", FontName = ""; // "" = Segoe UI Variable Text
    public string Alarms = "", MeetA = "", MeetB = ""; // Alarms: see Alarms.Parse; MeetA/B: the meeting planner's time zone ids ("" = this PC)
    public string Places = "Local=\nLondon=GMT Standard Time\nNew York=Eastern Standard Time\nTokyo=Tokyo Standard Time";

    public List<Place> List
    {
        get
        {
            return Places.Split('\n').Where(l => l.Contains('=')).Select(l =>
            {
                int i = l.IndexOf('=');
                return new Place { Name = l.Substring(0, i), Zone = l.Substring(i + 1) };
            }).ToList();
        }
        set { Places = string.Join("\n", value.Select(p => p.Name.Replace("=", "").Replace("\n", "") + "=" + p.Zone)); }
    }

    static IEnumerable<FieldInfo> Fields
    {
        get
        {
            return typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.FieldType == typeof(int) || f.FieldType == typeof(bool) || f.FieldType == typeof(string));
        }
    }

    // Set when the saved settings exist but couldn't be read. The clock then runs on defaults, and Save does nothing,
    // so those defaults can never overwrite the real settings. Restarting the app tries again.
    public static bool Unreadable;

    // Reads the settings, retrying a few times: the key can be briefly unreadable, e.g. while a backup is being
    // restored into it or another program has it busy.
    public static Settings Load()
    {
        if (Program.Demo)
            return new Settings
            {
                Alarms = "06:30|1|Gym|62\n07:15|1|Wake the kids|62\n13:00|0|Tokyo standup|8\n22:30|1|Wind down|127", Layer = 2, Style = Program.DemoStyle, ThemeName = Program.DemoTheme ?? "Signal Dark", X = 240, Y = 160, ShowOffset = Program.DemoFull, Seconds = Program.DemoFull, Scale = Program.DemoFull ? 106 : 100, Opacity = Program.DemoFull ? 95 : CommonMenu.DefaultOpacity,
                Places = (Program.DemoFull ? "Local=" + (char)10 + "" : "") + "London=GMT Standard Time\nNew York=Eastern Standard Time\nTokyo=Tokyo Standard Time\nSydney=AUS Eastern Standard Time\nSan Francisco=Pacific Standard Time"
            };
        Settings s = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) Thread.Sleep(500);
            bool ok;
            s = TryLoad(out ok);
            if (ok) { Unreadable = false; s.Opacity = CommonMenu.Migrate(s.Opacity); return s; }
        }
        Unreadable = true;
        MessageBox.Show("Kinetik Clock couldn't read its saved settings, so it's showing the default places for now.\n\n" +
            "Your settings haven't been changed, and nothing will be saved over them while this is showing. " +
            "Restart Kinetik Clock to try again" + (Backup.Exists ? ", or use right-click → Backup → Restore settings…" : "."),
            "Kinetik Clock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return s;
    }

    // ok is false when the settings are there but couldn't be read (a missing key is fine: first run).
    static Settings TryLoad(out bool ok)
    {
        ok = true;
        var s = new Settings();
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                if (k != null)
                    foreach (var f in Fields)
                    {
                        var v = k.GetValue(f.Name);
                        if (v == null) continue;
                        try
                        {
                            if (f.FieldType == typeof(string)) f.SetValue(s, v.ToString());
                            else if (f.FieldType == typeof(int)) f.SetValue(s, Convert.ToInt32(v));
                            else f.SetValue(s, Convert.ToInt32(v) != 0);
                        }
                        catch { ok = false; }
                    }
            using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                if (k != null && ok && k.GetValue("SignalLook") == null) { s.ThemeName = "Signal Dark"; s.SignalLook = 1; KinetikSuite.Look.Save("Signal Dark", "Signal"); } // 3.0.0: the new look, once
        }
        catch { ok = false; }
        if (s.ThemeName != "Auto" && s.ThemeName != "App" && !Theme.All.Any(t => string.Equals(t.Name, s.ThemeName, StringComparison.OrdinalIgnoreCase))) s.ThemeName = "Signal Dark"; // the other colour themes were cut in 3.1
        KinetikSuite.SettingsValidation.Sanitize(s); return s;
    }

    public void Save()
    {
        if (Program.Demo || Unreadable) return;
        KinetikSuite.SettingsValidation.Sanitize(this);
        if (KinetikSuite.RegistryFiles.CannotSave) return; // never save defaults over settings that couldn't be read
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                foreach (var f in Fields)
                {
                    var v = f.GetValue(this);
                    if (f.FieldType == typeof(bool)) k.SetValue(f.Name, (bool)v ? 1 : 0);
                    else if (f.FieldType == typeof(int)) k.SetValue(f.Name, (int)v);
                    else k.SetValue(f.Name, (string)v ?? "");
                }
        }
        catch { }
    }
}

// ======================================================================= Alarms, timers, stopwatch, focus, meeting planner, next event
// The logic is here, apart from the windows, so it can be tested. Alarms are saved in Settings.Alarms; timers, the stopwatch and
// the focus timer live only while the app runs.
class Alarm
{
    public int Hour, Minute, Days = 127; // Days: one bit per weekday (bit 0 Sunday); 0 = once
    public bool On = true;
    public string Label = "";
}

static class Alarms
{
    public const int EveryDay = 127, Weekdays = 62, Weekends = 65;

    // "07:30|1|Label|127" per line.
    public static List<Alarm> Parse(string s)
    {
        var list = new List<Alarm>();
        foreach (var line in (s ?? "").Split('\n'))
        {
            var p = line.Split('|'); int h, m, d;
            if (p.Length < 4 || !int.TryParse(p[0].Split(':')[0], out h) || p[0].Split(':').Length != 2 || !int.TryParse(p[0].Split(':')[1], out m) || !int.TryParse(p[3], out d)) continue;
            if (h < 0 || h > 23 || m < 0 || m > 59) continue;
            list.Add(new Alarm { Hour = h, Minute = m, On = p[1] == "1", Label = p[2], Days = d & 127 });
        }
        return list;
    }

    public static string Join(IEnumerable<Alarm> alarms)
    {
        return string.Join("\n", alarms.Select(a => a.Hour.ToString("00") + ":" + a.Minute.ToString("00") + "|" + (a.On ? 1 : 0) + "|" + (a.Label ?? "").Replace("|", " ").Replace("\n", " ") + "|" + a.Days));
    }

    // "7:30", "07:30", "6:45pm", "6.45 PM", "7 am", "1930": null when it isn't a time.
    public static TimeSpan? ParseTime(string text)
    {
        var m = Regex.Match((text ?? "").Trim().ToLowerInvariant(), @"^(\d{1,2})(?:[:.]?(\d{2}))?\s*(am|pm|a|p)?$");
        if (!m.Success) return null;
        int h = int.Parse(m.Groups[1].Value), min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        if (m.Groups[3].Success)
        {
            if (h < 1 || h > 12) return null;
            h = h % 12 + (m.Groups[3].Value[0] == 'p' ? 12 : 0);
        }
        else if (!m.Groups[2].Success && m.Groups[1].Value.Length > 2) return null;
        return h > 23 || min > 59 ? (TimeSpan?)null : new TimeSpan(h, min, 0);
    }

    public static string DaysText(int days)
    {
        return days == 0 ? "Once" : days == EveryDay ? "Every day" : days == Weekdays ? "Weekdays" : days == Weekends ? "Weekends" : string.Join(", ", new[] { 1, 2, 3, 4, 5, 6, 0 }.Where(b => (days >> b & 1) == 1).Select(b => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)b)));
    }

    // Every day, then weekdays, then weekends, then once.
    public static int NextRepeat(int days) { return days == EveryDay ? Weekdays : days == Weekdays ? Weekends : days == Weekends ? 0 : EveryDay; }

    // The alarms that go off in this minute, each only once (`fired` remembers them for a day); a one-off alarm is switched off.
    public static List<Alarm> Due(List<Alarm> alarms, DateTime now, HashSet<string> fired)
    {
        var due = new List<Alarm>();
        if (fired.Count > 200) fired.Clear();
        foreach (var a in alarms)
        {
            if (!a.On || a.Hour != now.Hour || a.Minute != now.Minute) continue;
            if (a.Days != 0 && (a.Days >> (int)now.DayOfWeek & 1) == 0) continue;
            if (!fired.Add(now.ToString("yyyyMMddHHmm") + "|" + a.Hour + ":" + a.Minute + a.Label)) continue;
            due.Add(a);
            if (a.Days == 0) a.On = false;
        }
        return due;
    }
}

class RunningTimer { public string Name = ""; public DateTime End; }

static class Dur
{
    // 04:32, or 1:04:32 from an hour up.
    public static string Span(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        int s = (int)Math.Ceiling(t.TotalSeconds);
        return s >= 3600 ? s / 3600 + ":" + (s / 60 % 60).ToString("00") + ":" + (s % 60).ToString("00") : (s / 60).ToString("00") + ":" + (s % 60).ToString("00");
    }

    // "90", "90s", "5m", "1h", "12:30" (minutes:seconds), "1h30m": null when it isn't a duration.
    public static TimeSpan? ParseDuration(string text)
    {
        text = (text ?? "").Trim().ToLowerInvariant();
        var colon = Regex.Match(text, @"^(\d{1,3}):(\d{2})$");
        if (colon.Success) return new TimeSpan(0, int.Parse(colon.Groups[1].Value), int.Parse(colon.Groups[2].Value));
        var parts = Regex.Match(text, @"^(?:(\d+)\s*h)?\s*(?:(\d+)\s*m(?:in)?)?\s*(?:(\d+)\s*s)?$");
        if (parts.Success && text != "" && text.Any(char.IsLetter))
            return new TimeSpan(parts.Groups[1].Success ? int.Parse(parts.Groups[1].Value) : 0, parts.Groups[2].Success ? int.Parse(parts.Groups[2].Value) : 0, parts.Groups[3].Success ? int.Parse(parts.Groups[3].Value) : 0);
        int n;
        return int.TryParse(text, out n) && n > 0 ? TimeSpan.FromMinutes(n) : (TimeSpan?)null; // a bare number is minutes
    }
}

class Watch
{
    public bool Running; public DateTime Since; public TimeSpan Before;
    public readonly List<TimeSpan> Laps = new List<TimeSpan>(); // elapsed time at each lap

    public TimeSpan Elapsed(DateTime now) { return Before + (Running ? now - Since : TimeSpan.Zero); }
    public void Start(DateTime now) { if (!Running) { Since = now; Running = true; } }
    public void Stop(DateTime now) { if (Running) { Before += now - Since; Running = false; } }
    public void Lap(DateTime now) { if (Running) Laps.Add(Elapsed(now)); }
    public void Reset() { Running = false; Before = TimeSpan.Zero; Laps.Clear(); }
    // How long lap i took.
    public TimeSpan Split(int i) { return Laps[i] - (i == 0 ? TimeSpan.Zero : Laps[i - 1]); }

    public static string Text(TimeSpan t)
    {
        return (t.TotalHours >= 1 ? (int)t.TotalHours + ":" + t.Minutes.ToString("00") : t.Minutes.ToString("00")) + ":" + t.Seconds.ToString("00") + "." + (t.Milliseconds / 10).ToString("00");
    }
}

// Pomodoro: focus, a short break, focus, a short break... and a long break after every fourth focus.
class Pomodoro
{
    public int Phase;        // 0 focus, 1 short break, 2 long break
    public int Done;         // focus sessions finished in this round
    public bool Running; public DateTime End; public TimeSpan Left;
    public string Name { get { return Phase == 0 ? "Focus" : Phase == 1 ? "Break" : "Long break"; } }
    public bool Active { get { return Running || Left > TimeSpan.Zero; } }

    public static TimeSpan Length(int phase, int focus, int brk, int longBrk) { return TimeSpan.FromMinutes(phase == 0 ? focus : phase == 1 ? brk : longBrk); }
    public TimeSpan Remaining(DateTime now) { return Running ? End - now : Left; }

    public void Start(DateTime now, int focus, int brk, int longBrk)
    {
        if (Running) return;
        if (Left <= TimeSpan.Zero) Left = Length(Phase, focus, brk, longBrk);
        End = now + Left; Running = true;
    }
    public void Pause(DateTime now) { if (Running) { Left = End - now; Running = false; } }
    public void Reset() { Phase = 0; Done = 0; Running = false; Left = TimeSpan.Zero; }

    // Moves on to the next phase and starts it. Returns the phase that just ended.
    public int Advance(DateTime now, int focus, int brk, int longBrk)
    {
        int ended = Phase;
        if (Phase == 0) { Done++; Phase = Done % 4 == 0 ? 2 : 1; }
        else Phase = 0;
        Left = TimeSpan.Zero; Running = false;
        Start(now, focus, brk, longBrk);
        return ended;
    }

    // True once when the running phase has run out (and the next one has begun).
    public bool Tick(DateTime now, int focus, int brk, int longBrk, out int ended)
    {
        ended = -1;
        if (!Running || now < End) return false;
        ended = Advance(now, focus, brk, longBrk);
        return true;
    }
}

// Two places' working hours, side by side.
static class Meeting
{
    // The hours of the day in `a` (0-23, on `day`) that are inside working hours in both places.
    public static List<int> Overlap(TimeZoneInfo a, TimeZoneInfo b, DateTime day, int from, int to)
    {
        var hours = new List<int>();
        for (int h = 0; h < 24; h++)
        {
            var inA = DateTime.SpecifyKind(day.Date.AddHours(h), DateTimeKind.Unspecified);
            if (a.IsInvalidTime(inA)) continue;
            var inB = TimeZoneInfo.ConvertTime(inA, a, b);
            if (h >= from && h < to && inB.Hour >= from && inB.Hour < to) hours.Add(h);
        }
        return hours;
    }

    // "9:00 to 11:00": the runs of hours, as clock times in the place they're counted in.
    public static List<string> Ranges(List<int> hours, bool use24h)
    {
        var res = new List<string>();
        for (int i = 0; i < hours.Count; )
        {
            int j = i; while (j + 1 < hours.Count && hours[j + 1] == hours[j] + 1) j++;
            Func<int, string> t = h => use24h ? h + ":00" : (h % 12 == 0 ? 12 : h % 12) + (h % 24 < 12 ? "am" : "pm");
            res.Add(t(hours[i]) + " to " + t(hours[j] + 1));
            i = j + 1;
        }
        return res;
    }
}

// The next calendar event, as Kinetik Calendar saves it: %LOCALAPPDATA%\KinetikCalendar\nextevent.tsv, one line of
// UTC start ticks, UTC end ticks, title, location and calendar, tab-separated (empty when nothing is coming up).
static class NextUp
{
    public class Item { public DateTime Start, End; public string Title, Location; }
    static DateTime stamp, looked; static Item cached;

    public static Item Parse(string line)
    {
        var p = (line ?? "").Split('\t'); long s, e;
        if (p.Length < 3 || !long.TryParse(p[0], out s) || !long.TryParse(p[1], out e) || s <= 0 || s > DateTime.MaxValue.Ticks || e > DateTime.MaxValue.Ticks) return null;
        return new Item { Start = new DateTime(s, DateTimeKind.Utc).ToLocalTime(), End = new DateTime(Math.Max(s, e), DateTimeKind.Utc).ToLocalTime(), Title = p[2], Location = p.Length > 3 && p[3] != "" ? p[3] : null };
    }

    public static Item Read()
    {
        if (Program.Demo) return Program.DemoNext ? new Item { Start = DateTime.Now.AddMinutes(25), End = DateTime.Now.AddMinutes(85), Title = "Design review" } : null;
        if ((DateTime.UtcNow - looked).TotalSeconds < 15) return cached; // the file is looked at every 15 seconds
        looked = DateTime.UtcNow;
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KinetikCalendar", "nextevent.tsv");
            var info = new FileInfo(file);
            if (!info.Exists) return cached = null;
            if (info.LastWriteTimeUtc != stamp) { stamp = info.LastWriteTimeUtc; cached = Parse(File.ReadAllText(file).Split('\n')[0].Trim()); }
        }
        catch { cached = null; }
        return cached;
    }

    // "Design review in 25 min", "Design review at 3:00pm", "Design review Tue 9:00am". Null once it has started.
    public static string Text(Item e, DateTime now, bool use24h)
    {
        if (e == null || e.Start <= now) return null;
        var d = e.Start - now;
        string when = d.TotalMinutes < 1 ? "now" : d.TotalMinutes < 60 ? "in " + (int)Math.Ceiling(d.TotalMinutes) + " min"
            : e.Start.Date == now.Date ? "at " + Clk(e.Start, use24h) : (e.Start.Date == now.Date.AddDays(1) ? "tomorrow " : e.Start.ToString("ddd ")) + Clk(e.Start, use24h);
        return e.Title + " " + when;
    }

    static string Clk(DateTime t, bool use24h) { return use24h ? t.ToString("H:mm") : t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant().Replace(" ", ""); }
}

// A bar of the day in two places, with working hours shaded and the hours both share lit up.
class MeetingStrip : Control
{
    public TimeZoneInfo A, B; public string NameA = "", NameB = ""; public int From = 9, To = 17; public DateTime Day = DateTime.Today;

    public MeetingStrip() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var look = KinetikSuite.Look.Current; var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(look.Card);
        if (A == null || B == null) return;
        float k = DeviceDpi / 96f, left = 74 * k, cw = (Width - left - 10 * k) / 24f, rh = 26 * k, top = 8 * k;
        var overlap = Meeting.Overlap(A, B, Day, From, To);
        using (var f = new Font("Segoe UI", 8f))
        using (var ink = new SolidBrush(look.Text)) using (var soft = new SolidBrush(look.Sub))
        {
            for (int row = 0; row < 2; row++)
            {
                var tz = row == 0 ? A : B; float y = top + row * (rh + 6 * k);
                g.DrawString(row == 0 ? NameA : NameB, f, ink, new RectangleF(10 * k, y, left - 14 * k, rh), new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
                for (int h = 0; h < 24; h++)
                {
                    var inA = DateTime.SpecifyKind(Day.Date.AddHours(h), DateTimeKind.Unspecified);
                    int local = row == 0 ? h : (A.IsInvalidTime(inA) ? h : TimeZoneInfo.ConvertTime(inA, A, B).Hour);
                    bool work = local >= From && local < To, both = overlap.Contains(h);
                    var cell = new RectangleF(left + h * cw + 0.5f * k, y, cw - 1 * k, rh);
                    using (var b = new SolidBrush(both ? Color.FromArgb(230, look.Accent) : work ? Color.FromArgb(70, look.Accent) : Color.FromArgb(40, look.Sub))) g.FillRectangle(b, cell);
                    if (h % 3 == 0 || row == 1)
                        g.DrawString(local.ToString(), f, both ? ink : soft, cell, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                }
            }
        }
    }
}

// The window an alarm opens: the time and label, a sound that repeats until you answer, Snooze (5 minutes) and Dismiss.
class AlarmForm : Form
{
    readonly System.Windows.Forms.Timer beep = new System.Windows.Forms.Timer { Interval = 2500 };

    public AlarmForm(string time, string label, Action snooze)
    {
        var look = KinetikSuite.Look.Current;
        float k = DeviceDpi / 96f;
        Text = "Alarm";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; TopMost = true;
        BackColor = look.Bg; ForeColor = look.Text; Font = new Font("Segoe UI", 10f);
        ClientSize = new Size((int)(340 * k), (int)(190 * k));
        var big = new Label { Text = time, Font = new Font("Segoe UI", 30f, FontStyle.Bold), AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Top, Height = (int)(78 * k), ForeColor = look.Text };
        var text = new Label { Text = label == "" ? "Alarm" : label, AutoSize = false, TextAlign = ContentAlignment.TopCenter, Dock = DockStyle.Top, Height = (int)(40 * k), ForeColor = look.Sub };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = look.Bg, Padding = new Padding((int)(16 * k), (int)(6 * k), (int)(16 * k), (int)(16 * k)) };
        var dismiss = new KinetikSuite.FlatButton("Dismiss", true, k) { Font = Font }; dismiss.Click += (s, e) => Close();
        var snz = new KinetikSuite.FlatButton("Snooze 5 min", false, k) { Font = Font }; snz.Click += (s, e) => { snooze(); Close(); };
        bar.Controls.Add(dismiss); bar.Controls.Add(snz);
        Controls.Add(text); Controls.Add(big); Controls.Add(bar);
        beep.Tick += (s, e) => System.Media.SystemSounds.Exclamation.Play();
        Shown += (s, e) => { Activate(); System.Media.SystemSounds.Exclamation.Play(); beep.Start(); };
        FormClosed += (s, e) => beep.Dispose();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        KinetikSuite.Look.Current.Window(Handle); // title bar in the Kinetik apps' theme
    }
}

static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "Kinetik Clock";

    public static bool IsOn
    {
        get
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(Name) != null; }
            catch { return false; }
        }
    }

    public static void Set(bool on)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue(Name, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(Name, false);
        }
        catch { }
    }
}

// ======================================================================= Themes (same set as Kinetik Calendar)
class Theme
{
    public readonly string Name;
    public readonly Color Bg, Text, Sub, Accent;
    public readonly bool Light;
    public bool Run; // Runner: yellow, Bahnschrift type
    public bool Sig; // Signal and Runner: square card, orange rule, Impact type (needs Impact installed, see Clock.SigOn)
    public static readonly Color SigInk = Color.FromArgb(8, 8, 7);

    public Theme(string name, Color bg, Color text, Color sub, Color accent, bool light)
    {
        Name = name; Bg = bg; Text = text; Sub = sub; Accent = accent; Light = light; Sig = name.StartsWith("Signal") || name.StartsWith("Runner"); Run = name.StartsWith("Runner");
    }

    public Color Label { get { return Run && Light ? C(0, 112, 176) : Accent; } } // accent as text colour: a deeper blue on Runner Light
    public Color Line { get { return Run ? (Light ? C(190, 194, 193) : C(60, 70, 73)) : Sig ? (Light ? C(217, 211, 197) : C(42, 45, 48)) : Term ? Color.FromArgb(110, Sub) : Light ? Color.FromArgb(30, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255); } }

    static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

    // The terminal themes (the same green, amber and yellow as Kinetik's dashboard and Kinetik Screen) draw in a
    // monospace font unless a font is picked, and their divider lines glow in the theme's colour.
    public bool Term { get { return IsTerm(Name); } }
    public static bool IsTerm(string name) { return name == "Terminal" || name == "Amber terminal" || name == "Yellow terminal"; }
    static string mono;
    public static string Mono
    {
        get
        {
            if (mono == null)
            {
                mono = "Consolas";
                try { using (var f = new Font("Cascadia Mono", 10f)) if (f.Name == "Cascadia Mono") mono = "Cascadia Mono"; } catch { }
            }
            return mono;
        }
    }

    public static readonly Theme[] All =
    {
        new Theme("Signal dark", C(13, 14, 15), C(244, 241, 234), C(141, 146, 150), C(255, 90, 0), false),
        new Theme("Signal OLED", C(0, 0, 0), C(244, 241, 234), C(141, 146, 150), C(255, 90, 0), false),
        new Theme("Signal light", C(247, 243, 235), C(8, 8, 7), C(107, 102, 92), C(255, 90, 0), true),
        new Theme("Runner dark", C(18, 22, 24), C(247, 247, 242), C(176, 190, 192), C(255, 242, 0), false),
        new Theme("Runner OLED", C(0, 0, 0), C(247, 247, 242), C(176, 190, 192), C(255, 242, 0), false),
        new Theme("Runner light", C(244, 244, 242), C(10, 10, 10), C(76, 85, 85), C(0, 150, 220), true),
        new Theme("Runner cyan", C(10, 29, 44), C(233, 249, 250), C(157, 198, 208), C(0, 235, 230), false),
    };

    public static Theme Get(string name)
    {
        // "App" follows the theme and accent colour every Kinetik app shares.
        if (name == "App") { var l = KinetikSuite.Look.Current; return new Theme("App", l.Card, l.Text, l.Sub, l.Accent, l.Light) { Sig = l.Name != null && (l.Name.StartsWith("Signal") || l.Name.StartsWith("Runner")), Run = l.Name != null && l.Name.StartsWith("Runner") }; }
        if (name == "Auto")
        {
            bool light = false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    light = k != null && Convert.ToInt32(k.GetValue("AppsUseLightTheme", 0)) == 1;
            }
            catch { }
            return Get(light ? "Signal Light" : "Signal Dark");
        }
        foreach (var t in All) if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) return t;
        return All[0];
    }
}

// ======================================================================= Drawing helpers
static class Draw
{
    public static string Family = HasFont("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    public static readonly string[] FontChoices = { "Segoe UI Variable Text", "Segoe UI", "Bahnschrift", "Calibri", "Aptos", "Inter", "Cascadia Code", "Consolas", "Verdana", "Georgia" };

    public static bool HasFont(string name)
    {
        try { using (var f = new FontFamily(name)) return f.Name == name; } catch { return false; }
    }

    public static Color Mix(Color a, Color b, float t)
    {
        t = Math.Max(0, Math.Min(1, t));
        return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    // The display face of the Signal and Runner looks: Impact, or Bahnschrift Bold in Runner. pt is in points.
    public static bool HasDisplay(Theme t) { return HasFont(t.Run ? "Bahnschrift" : "Impact"); }
    public static Font Display(Theme t, float pt)
    {
        bool run = t.Run && HasFont("Bahnschrift");
        return new Font(run ? "Bahnschrift" : "Impact", run ? pt * 0.9f : pt, run ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
    }

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        rad = Math.Min(rad, Math.Min(r.Width, r.Height) / 2);
        if (rad < 0.5f) { p.AddRectangle(r); return p; } // square corners (Signal): a zero-size arc is invalid in GDI+
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// A premultiplied-alpha bitmap backed by a DIB, pushed to a layered window with UpdateLayeredWindow (as in Kinetik).
sealed class DibSurface : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER
    {
        public int Size, Width, Height; public short Planes, BitCount;
        public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLEND b, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    IntPtr memDC, dib, oldObj;
    Bitmap bmp;
    int w, h;

    public Bitmap Canvas(int width, int height)
    {
        if (dib != IntPtr.Zero && width == w && height == h) return bmp;
        Free();
        memDC = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFOHEADER { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        IntPtr bits;
        dib = CreateDIBSection(memDC, ref bmi, 0, out bits, IntPtr.Zero, 0);
        oldObj = SelectObject(memDC, dib);
        bmp = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
        w = width; h = height;
        return bmp;
    }

    public void Push(IntPtr hwnd, int x, int y)
    {
        var size = new SIZE { CX = w, CY = h };
        var src = new POINT();
        var pos = new POINT { X = x, Y = y };
        var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
        UpdateLayeredWindow(hwnd, IntPtr.Zero, ref pos, ref size, memDC, ref src, 0, ref blend, 2);
    }

    void Free()
    {
        if (bmp != null) { bmp.Dispose(); bmp = null; }
        if (memDC != IntPtr.Zero) { SelectObject(memDC, oldObj); DeleteDC(memDC); memDC = IntPtr.Zero; }
        if (dib != IntPtr.Zero) { DeleteObject(dib); dib = IntPtr.Zero; }
    }

    public void Dispose() { Free(); }
}

// A card's soft shadow: stacked, slightly larger translucent shapes. Those anti-aliased fills over the whole card cost
// more than the rest of a frame put together, so they're drawn once into a bitmap and copied while nothing about them changes.
sealed class ShadowCache : IDisposable
{
    Bitmap bmp; string key;

    // Lays the shadow into the (cleared) w × h target. look sums up everything draw depends on.
    public void Paint(Graphics target, int w, int h, string look, Action<Graphics> draw)
    {
        var k = w + "x" + h + "|" + look + "|" + (int)target.SmoothingMode + (int)target.PixelOffsetMode;
        if (k != key || bmp == null)
        {
            if (bmp == null || bmp.Width != w || bmp.Height != h) { if (bmp != null) bmp.Dispose(); bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb); }
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = target.SmoothingMode; g.PixelOffsetMode = target.PixelOffsetMode;
                draw(g);
            }
            key = k;
        }
        bmp.SetResolution(target.DpiX, target.DpiY); // so it's copied 1:1
        var mode = target.CompositingMode;
        target.CompositingMode = CompositingMode.SourceCopy;
        target.DrawImageUnscaled(bmp, 0, 0);
        target.CompositingMode = mode;
    }

    public void Dispose() { if (bmp != null) bmp.Dispose(); bmp = null; key = null; }
}

class DarkColors : ProfessionalColorTable
{
    static Color Bg { get { return KinetikSuite.Look.Current.Card; } }
    static Color Hi { get { return KinetikSuite.Look.Current.Hover; } }
    static Color Edge { get { return KinetikSuite.Look.Current.Border; } }
    public override Color ToolStripDropDownBackground { get { return Bg; } }
    public override Color ImageMarginGradientBegin { get { return Bg; } }
    public override Color ImageMarginGradientMiddle { get { return Bg; } }
    public override Color ImageMarginGradientEnd { get { return Bg; } }
    public override Color MenuBorder { get { return Edge; } }
    public override Color MenuItemBorder { get { return Hi; } }
    public override Color MenuItemSelected { get { return Hi; } }
    public override Color MenuItemSelectedGradientBegin { get { return Hi; } }
    public override Color MenuItemSelectedGradientEnd { get { return Hi; } }
    public override Color MenuItemPressedGradientBegin { get { return Hi; } }
    public override Color MenuItemPressedGradientEnd { get { return Hi; } }
    public override Color SeparatorDark { get { return Edge; } }
    public override Color SeparatorLight { get { return Edge; } }
    public override Color CheckBackground { get { return KinetikSuite.Look.Current.Hover; } }
    public override Color CheckSelectedBackground { get { return KinetikSuite.Look.Current.Hover; } }
    public override Color CheckPressedBackground { get { return KinetikSuite.Look.Current.Hover; } }
}

class DarkMenu : ToolStripProfessionalRenderer
{
    public DarkMenu() : base(new DarkColors()) { RoundedEdges = false; }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? KinetikSuite.Look.Current.Text : KinetikSuite.Look.Current.Sub;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = KinetikSuite.Look.Current.Sub;
        base.OnRenderArrow(e);
    }
}

// ======================================================================= The widget
class ClockForm : Form
{
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr h, string n);
    bool HubHid { get { return GetProp(Handle, "KinetikHubHidden") != IntPtr.Zero; } } // set by Kinetik Hub's "Hide all widgets"
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

    readonly Settings c = Settings.Load();
    readonly DibSurface surface = new DibSurface();
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip menu = KinetikSuite.MenuFocus.Attach(new ContextMenuStrip());
    int layer, winW, winH, margin;
    float u = 1;
    bool dragging, moved, resizing;
    int startScale, startW;
    Point grab, downAt;
    string lastKey;
    ThemePicker picker;
    readonly List<RunningTimer> timers = new List<RunningTimer>();
    readonly Pomodoro focus = new Pomodoro();
    readonly Watch watch = new Watch();
    readonly HashSet<string> firedAlarms = new HashSet<string>();
    ToolsForm tools;
    string footer = ""; // the line under the places: running timers and the next calendar event

    public ClockForm()
    {
        Widgets.Attach(this, (dx, dy) => { c.X += dx; c.Y += dy; SetWindowPos(Handle, IntPtr.Zero, c.X, c.Y, 0, 0, 0x1 | 0x4 | 0x10); }, () => c.Save(), () => c.Locked);
        layer = c.Layer;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "Kinetik Clock";
        menu.Opening += (s, e) => BuildMenu();
        try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { tray.Icon = SystemIcons.Application; }
        tray.Text = Program.Demo ? "Kinetik Clock (demo)" : "Kinetik Clock";
        Backup.BeforeExit = () => tray.Visible = false;
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        tick.Tick += (s, e) => { Tick(); CheckTools(); Render(false); };
        if (Program.Demo) // made-up running things for screenshots
        {
            timers.Add(new RunningTimer { Name = "Pasta timer", End = DateTime.Now.AddSeconds(252) });
            focus.Start(DateTime.Now, c.FocusMin, c.ShortMin, c.LongMin); focus.End = DateTime.Now.AddSeconds(1110); focus.Done = 1;
        }
        SystemEvents.TimeChanged += OnTimeChanged;
        SystemEvents.SessionSwitch += OnSession;
    }

    void OnTimeChanged(object sender, EventArgs e) { KinetikSuite.Ui.Post(this, () => { TimeZoneInfo.ClearCachedData(); Tick(); Render(true); }); }

    // Nothing redraws while the PC is locked (with seconds on, that's once a second); it catches up on unlock.
    void OnSession(object s, SessionSwitchEventArgs e)
    {
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (e.Reason == SessionSwitchReason.SessionLock) tick.Stop();
                else if (e.Reason == SessionSwitchReason.SessionUnlock) { Tick(); Render(true); }
            }));
        }
        catch { }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 | 0x80 | 0x08000000; // LAYERED | TOOLWINDOW | NOACTIVATE
            if (layer == 2) cp.ExStyle |= 0x8;          // TOPMOST
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE → MA_NOACTIVATE
        if (m.Msg == 0x46 && layer == 0) // WM_WINDOWPOSCHANGING: "on the desktop" keeps it underneath every other window
        {
            var wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & 0x4) == 0) { wp.hwndInsertAfter = new IntPtr(1); Marshal.StructureToPtr(wp, m.LParam, false); }
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Tick();
        Render(true);
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated) CreateHandle();
        base.SetVisibleCore(false); // shown by Render() with SW_SHOWNA, so it never steals focus
        // the first Render ran while the handle was created, and the line above hid it again: show it now,
        // not when the next minute turns over
        if (value) BeginInvoke((Action)(() => Render(true)));
    }

    protected override void Dispose(bool disposing)
    {
        surface.Dispose();
        if (disposing) { SystemEvents.SessionSwitch -= OnSession; SystemEvents.TimeChanged -= OnTimeChanged; }
        if (disposing) { tick.Dispose(); tray.Dispose(); menu.Dispose(); DisposeFonts(); shadow.Dispose(); if (textLayer != null) textLayer.Dispose(); }
        base.Dispose(disposing);
    }

    // Wakes up just after the next second (or minute) turns over, so the display never lags behind the system clock.
    void Tick()
    {
        var now = DateTime.Now;
        int ms = Fast ? 1000 - now.Millisecond : (60 - now.Second) * 1000 - now.Millisecond;
        tick.Interval = Math.Max(50, ms + 20);
        tick.Start();
    }

    // ---- mouse: drag to move, right-click for the menu
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            downAt = Cursor.Position; moved = false;
            if (!c.Locked && OnGrip(e.Location)) { resizing = true; startScale = c.Scale; startW = winW - 2 * margin; }
            else if (!c.Locked) { dragging = true; grab = new Point(Cursor.Position.X - c.X, Cursor.Position.Y - c.Y); }
        }
        base.OnMouseDown(e);
    }

    // Bottom-right corner of the card: drag to resize (changes Size %).
    bool OnGrip(Point p) { int g = (int)(20 * u); return p.X > winW - margin - g && p.Y > winH - margin - g && p.X < winW - margin && p.Y < winH - margin; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (resizing)
        {
            int s = (int)Math.Round(startScale * (startW + Cursor.Position.X - downAt.X) / (double)startW);
            c.Scale = Math.Max(50, Math.Min(300, s)); moved = true;
            Render(false);
            return;
        }
        if (!dragging) Cursor = !c.Locked && OnGrip(e.Location) ? Cursors.SizeNWSE : Cursors.Default;
        if (dragging && (moved || Math.Abs(Cursor.Position.X - downAt.X) + Math.Abs(Cursor.Position.Y - downAt.Y) > 4))
        {
            moved = true;
            var p = Snap(new Point(Cursor.Position.X - grab.X, Cursor.Position.Y - grab.Y));
            Widgets.Drag(this, p.X - c.X, p.Y - c.Y);
            c.X = p.X; c.Y = p.Y;
            SetWindowPos(Handle, IntPtr.Zero, p.X, p.Y, 0, 0, 0x1 | 0x4 | 0x10); // NOSIZE | NOZORDER | NOACTIVATE
            Cursor = Cursors.SizeAll;
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if ((dragging || resizing) && moved) c.Save(); Widgets.Commit(this);
            dragging = resizing = false;
            Cursor = Cursors.Default;
        }
        else if (e.Button == MouseButtons.Right) menu.Show(Cursor.Position);
        base.OnMouseUp(e);
    }

    // Pulls the card flush to a screen edge (with a small gap) when it's dragged close to one.
    Point Snap(Point p)
    {
        if (!c.Snap) return p;
        p = Widgets.Snap(this, p);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        int gap = (int)(12 * DeviceDpi / 96f), reach = (int)(18 * u);
        int left = p.X + margin, top = p.Y + margin, right = p.X + winW - margin, bottom = p.Y + winH - margin;
        if (Math.Abs(left - (wa.Left + gap)) < reach) p.X = wa.Left + gap - margin;
        else if (Math.Abs(right - (wa.Right - gap)) < reach) p.X = wa.Right - gap - winW + margin;
        if (Math.Abs(top - (wa.Top + gap)) < reach) p.Y = wa.Top + gap - margin;
        else if (Math.Abs(bottom - (wa.Bottom - gap)) < reach) p.Y = wa.Bottom - gap - winH + margin;
        return p;
    }

    void EnsurePosition()
    {
        if (c.X == int.MinValue || !Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(c.X, c.Y, winW, winH))))
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            int gap = (int)(12 * DeviceDpi / 96f);
            c.X = wa.Right - gap - winW + margin;
            c.Y = wa.Top + gap - margin;
        }
    }

    // ---- painting
    // "Today · same time · Sun", shortened to what fits: drop "Today · ", then the weekday, then the day word entirely.
    string OffsetLine(Graphics g, DateTime local, DateTime there, float width)
    {
        string full = OffsetText(local, there) + " · " + there.ToString("ddd");
        foreach (var t in new[] { full, full.Replace("Today · ", ""), OffsetText(local, there).Replace("Today · ", ""), OffsetText(local, there).Split((char)183).Last().Trim() })
            if (g.MeasureString(t, subF, 1000, fmtL).Width <= width) return t;
        return full;
    }

    // 0 and 1 are the original styles. 2 to 5 keep the same multi-city card with a different row.
    static readonly string[] StyleNames = { "Dials", "Compact", "Daylight", "Orbit", "Big type", "Galaxy" };
    bool homeRow; // while painting: this row is the Signal accent block
    bool Dial { get { return c.Style == 0 || c.Style == 3 || c.Style == 5; } }
    bool TwoLine { get { return Dial || c.Style == 2 || c.Style == 4; } }
    Theme Th { get { return Theme.Get(c.ThemeName); } }
    bool SigOn { get { return Th.Sig && Draw.HasDisplay(Th); } }
    // The suite header (same on Stats, Calendar, Feeds, Kite and Weather): a 5 px accent bar, the title, and a 2 px rule ending at 48 px, all in whole pixels.
    float Pad { get { return (SigOn ? 16 : 14) * u; } }
    float Bar { get { return (float)Math.Round(5 * u); } }
    float HeadH { get { return (float)Math.Round(48 * u); } }
    float Hdr { get { return SigOn ? HeadH - Pad : 0; } } // the first row starts right under the rule
    bool Hero { get { return SigOn && c.Style == 4; } } // Signal + Big type: the first place is a huge time
    float RowHAt(int i) { return Hero && i == 0 ? 104 * u : i == 0 && SigOn ? RowH * 2 : RowH; } // Signal/Runner: the local place takes two rows
    float RowH { get { return (c.Style == 1 ? 40 : c.Style == 4 ? 60 : c.Style == 2 ? 58 : 54) * u; } }

    string TimeText(DateTime t, out string suffix)
    {
        suffix = "";
        string s = c.Use24h ? t.ToString(c.Seconds ? "HH:mm:ss" : "HH:mm") : t.ToString(c.Seconds ? "h:mm:ss" : "h:mm");
        if (!c.Use24h) suffix = t.Hour < 12 ? "AM" : "PM";
        return s;
    }

    // "Tomorrow · +9 hrs", "Today · −2½ hrs", "Same time"
    static string OffsetText(DateTime local, DateTime there)
    {
        double hrs = Math.Round((there - local).TotalMinutes) / 60.0;
        string day = there.Date > local.Date ? "Tomorrow" : there.Date < local.Date ? "Yesterday" : "Today";
        if (Math.Abs(hrs) < 0.01) return day + " · same time";
        double a = Math.Abs(hrs);
        string n = a % 1 == 0 ? a.ToString("0") : a % 1 == 0.5 ? Math.Floor(a) + "½" : a % 1 == 0.25 ? Math.Floor(a) + "¼" : a % 1 == 0.75 ? Math.Floor(a) + "¾" : a.ToString("0.##");
        if (n.StartsWith("0") && n.Length > 1) n = n.Substring(1);
        return day + " · " + (hrs > 0 ? "+" : "−") + n + (a == 1 ? " hr" : " hrs");
    }

    public void Render(bool force)
    {
        if (IsDisposed || !IsHandleCreated) return;
        var places = c.List;
        var nowUtc = DateTime.UtcNow;
        if (!Program.Demo && places.Count > 0) Widgets.Status(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, places[0].Tz).ToString(c.Use24h ? "HH:mm" : "h:mm tt") + " " + places[0].Name);
        footer = FooterText(nowUtc);
        string key = c.Places + "|" + footer + "|" + c.Style + c.ThemeName + c.Use24h + c.Seconds + c.ShowOffset + c.Width + c.Scale + c.Opacity
            + "|" + nowUtc.ToString(Fast ? "HHmmss" : "HHmm") + Theme.Get(c.ThemeName).Name;
        if (key == lastKey && !force) return;
        lastKey = key;

        var screen = c.X == int.MinValue ? Screen.PrimaryScreen : Screen.FromPoint(new Point(c.X + 40, c.Y + 40));
        u = DeviceDpi / 96f * c.Scale / 100f;
        margin = (int)(14 * u);
        float pad = Pad;
        float rowsH = 0; for (int i = 0; i < Math.Max(1, places.Count); i++) rowsH += RowHAt(i);
        int cardW = (int)(c.Width * u), cardH = (int)(pad * 2 + Hdr + rowsH + (footer != "" ? 26 * u : 0));
        winW = cardW + margin * 2; winH = cardH + margin * 2;

        bool wantThrough = c.Locked && c.ClickThrough;
        int ex = GetWindowLong(Handle, -20);
        SetWindowLong(Handle, -20, wantThrough ? ex | 0x20 : ex & ~0x20); // TRANSPARENT: clicks fall through

        EnsurePosition();
        var bmp = surface.Canvas(winW, winH);
        using (var g = Graphics.FromImage(bmp)) PaintCard(g, places, nowUtc, cardW, cardH, pad);
        var shot = Program.Demo ? Environment.GetEnvironmentVariable("KINETIK_SHOT") : null; // demo only: save the rendered card for screenshots
        if (shot != null) try { bmp.Save(shot); } catch { }
        surface.Push(Handle, c.X, c.Y);
        Widgets.Publish(Handle, margin); ShowWindow(Handle, Widgets.Hidden || HubHid ? 0 : 8); // SW_SHOWNA
        if (layer == 0) SetWindowPos(Handle, new IntPtr(1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);       // bottom of the pile
        else if (layer == 2) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // stay on top
    }

    Bitmap textLayer;
    readonly ShadowCache shadow = new ShadowCache();
    string Fam { get { return c.FontName != "" && Draw.HasFont(c.FontName) ? c.FontName : Theme.IsTerm(c.ThemeName) ? Theme.Mono : Draw.Family; } }

    // The card's fonts, made again only when the font, size or style changes rather than every second.
    Font nameF, subF, timeF, ampmF, impF, heroF, homeF;
    string fontKey;
    static readonly StringFormat fmtR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    static readonly StringFormat fmtL = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

    static readonly StringFormat fmtHead = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

    void EnsureFonts()
    {
        float dpiFix = DeviceDpi / 96f;
        var key = Fam + "|" + u + "|" + dpiFix + "|" + c.Style + c.Seconds + SigOn;
        if (key == fontKey) return;
        DisposeFonts();
        var fam = Fam;
        nameF = new Font(fam, 11 * u / dpiFix, FontStyle.Bold, GraphicsUnit.Point);
        subF = new Font(fam, 8.5f * u / dpiFix, GraphicsUnit.Point);
        timeF = new Font(fam, (c.Style == 4 ? (c.Seconds ? 20 : 25) : Dial ? 19 : 16) * u / dpiFix, c.Style == 4 ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
        ampmF = new Font(fam, 8.5f * u / dpiFix, FontStyle.Bold, GraphicsUnit.Point);
        if (SigOn)
        {
            timeF.Dispose(); timeF = Draw.Display(Th, (c.Style == 4 ? (c.Seconds ? 21 : 25) : Dial ? 21 : 18) * u / dpiFix);
            impF = Draw.Display(Th, 16.5f * u / dpiFix);
            heroF = Draw.Display(Th, (c.Seconds ? 44 : 62) * u / dpiFix);
            homeF = Draw.Display(Th, (c.Seconds ? 34 : 42) * u / dpiFix);
        }
        fontKey = key;
    }

    void DisposeFonts()
    {
        foreach (var f in new[] { nameF, subF, timeF, ampmF, impF, heroF, homeF }) if (f != null) f.Dispose();
        nameF = subF = timeF = ampmF = impF = heroF = homeF = null; fontKey = null;
    }

    void PaintCard(Graphics target, List<Place> places, DateTime nowUtc, int cardW, int cardH, float pad)
    {
        var th = Theme.Get(c.ThemeName);
        target.Clear(Color.Transparent);
        target.SmoothingMode = SmoothingMode.AntiAlias;
        target.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var card = new RectangleF(margin, margin, cardW, cardH);
        float rad = SigOn ? 0 : 16 * u;
        // soft shadow
        shadow.Paint(target, winW, winH, card + "|" + u + "|" + c.Opacity, sg =>
        {
            for (int i = 1; i <= 6; i++)
                using (var p = Draw.Round(RectangleF.Inflate(card, i * 1.6f * u, i * 1.6f * u), rad + i * 1.6f * u))
                using (var b = new SolidBrush(Color.FromArgb((int)(14 * c.Opacity / 100f / i), 0, 0, 0))) sg.FillPath(b, p);
        });

        // ClearType needs solid pixels behind the text. So for a mostly opaque card, the card is drawn solid with ClearType text
        // on a layer, and the whole layer is then blended in at the card's opacity. A very see-through card keeps grayscale text.
        int alpha = 255 * c.Opacity / 100;
        bool crisp = alpha >= 150;
        var g = target;
        if (crisp)
        {
            if (textLayer == null || textLayer.Width != winW || textLayer.Height != winH) { if (textLayer != null) textLayer.Dispose(); textLayer = new Bitmap(winW, winH, PixelFormat.Format32bppPArgb); }
            g = Graphics.FromImage(textLayer);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.TextContrast = 2;
        }
        else g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        try { PaintContent(g, th, card, rad, crisp ? 255 : alpha, places, nowUtc, pad); }
        finally
        {
            if (crisp)
            {
                g.Dispose();
                if (alpha >= 255) target.DrawImageUnscaled(textLayer, 0, 0);
                else
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = alpha / 255f });
                        target.DrawImage(textLayer, new Rectangle(0, 0, textLayer.Width, textLayer.Height), 0, 0, textLayer.Width, textLayer.Height, GraphicsUnit.Pixel, ia);
                    }
            }
        }
    }

    void PaintContent(Graphics g, Theme th, RectangleF card, float rad, int alpha, List<Place> places, DateTime nowUtc, float pad)
    {
        using (var p = Draw.Round(card, rad))
        {
            using (var b = new SolidBrush(Color.FromArgb(alpha, th.Bg))) g.FillPath(b, p);
            if (c.Style == 5)
            {
                // galaxy: a diagonal accent tint and a gradient edge from the accent through blue to the line colour
                using (var b = new LinearGradientBrush(card, Color.FromArgb(alpha * 55 / 255, th.Accent), Color.FromArgb(0, th.Accent), 45f) { InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(alpha * 55 / 255, th.Accent), Color.FromArgb(0, th.Accent), Color.FromArgb(0, th.Accent) }, Positions = new[] { 0f, 0.45f, 1f } } }) g.FillPath(b, p);
                using (var eb = new LinearGradientBrush(card, th.Accent, th.Line, 45f) { InterpolationColors = new ColorBlend { Colors = new[] { th.Accent, Draw.Mix(th.Accent, Color.FromArgb(29, 123, 219), 0.6f), th.Line }, Positions = new[] { 0f, 0.4f, 1f } } })
                using (var pen = new Pen(eb, 1.6f * u)) g.DrawPath(pen, p);
            }
            else if (!SigOn) using (var pen = new Pen(th.Line, 1)) g.DrawPath(pen, p); // Signal and Runner cards have no outline
        }
        bool sig = SigOn;
        if (sig) using (var b = new SolidBrush(th.Accent)) g.FillRectangle(b, card.X, card.Y, card.Width, Bar); // the orange rule across the top

        var local = DateTime.Now;
        if (places.Count == 0)
        {
            using (var f = new Font(Fam, 10 * u / (DeviceDpi / 96f), GraphicsUnit.Point))
            using (var b = new SolidBrush(th.Sub))
                g.DrawString("Right-click to add a place", f, b, card.X + pad, card.Y + pad);
            return;
        }


        EnsureFonts();
        using (var text = new SolidBrush(th.Text))
        using (var sub = new SolidBrush(th.Sub))
        {
            float y = card.Y + pad, rh = RowH;
            if (sig)
            {
                float rule = (float)Math.Round(2 * u), bandH = HeadH - Bar - rule, ih = impF.GetHeight(g);
                g.DrawString("WORLD CLOCK", impF, text, new RectangleF(card.X + pad, card.Y + Bar + (bandH - ih) / 2, card.Width - pad * 2, ih + u), fmtHead);
                g.DrawString(DateTime.Now.ToString("ddd d MMM").ToUpperInvariant(), subF, sub, new RectangleF(card.X + pad, card.Y + Bar, card.Width - pad * 2, bandH), fmtR);
                g.FillRectangle(text, card.X, card.Y + HeadH - rule, card.Width, rule);
                y = card.Y + Hdr + pad;
            }
            for (int i = 0; i < places.Count; i++, y += rh)
            {
                rh = RowHAt(i);
                var pl = places[i];
                var there = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, pl.Tz);
                homeRow = sig && i == 0 && !Hero; // the first place is the solid accent block
                if (sig) { text.Color = homeRow ? Theme.SigInk : th.Text; sub.Color = homeRow ? Color.FromArgb(185, Theme.SigInk) : th.Sub; }
                if (homeRow) using (var hb = new SolidBrush(th.Accent)) g.FillRectangle(hb, card.X, y, card.Width, rh);
                else if (i > 0) using (var pen = new Pen(th.Line, 1)) g.DrawLine(pen, card.X + pad, y, card.Right - pad, y);

                float x = card.X + pad;
                if (Hero && i == 0)
                {
                    string hs, ht = TimeText(there, out hs);
                    var hsz = g.MeasureString(ht, heroF, 600, fmtL);
                    g.DrawString(ht, heroF, text, new RectangleF(x, y + 2 * u, card.Width, rh - 12 * u), fmtL);
                    using (var lb = new SolidBrush(th.Label))
                        g.DrawString((hs != "" ? hs + " · " : "") + (pl.Name == "" ? "LOCAL" : pl.Name.ToUpperInvariant()), ampmF, lb, x + hsz.Width - 6 * u, y + rh - 34 * u);
                    using (var pen = new Pen(th.Text, 4 * u)) g.DrawLine(pen, x, y + rh - 4 * u, card.Right - pad, y + rh - 4 * u);
                    continue;
                }
                if (homeRow)
                {
                    // the local place on two rows: name and offset above, a big time below, the dial at the right
                    string hs, ht = TimeText(there, out hs);
                    float dd = Dial ? rh * 0.72f : 0, dx = card.Right - pad - dd;
                    if (Dial)
                    {
                        var dr = new RectangleF(dx, y + (rh - dd) / 2, dd, dd);
                        if (c.Style == 3) { DrawOrbit(g, dr, there, th); dr.Inflate(-6 * u, -6 * u); }
                        DrawDial(g, dr, there, th);
                    }
                    g.DrawString((pl.Name == "" ? "LOCAL" : pl.Name.ToUpperInvariant()) + "  ·  " + OffsetText(local, there).Split('·').Last().Trim() + " · " + there.ToString("ddd"), ampmF, sub, new RectangleF(x, y + 9 * u, dx - x, 20 * u), fmtL);
                    var hw = g.MeasureString(ht, homeF, 600, fmtL).Width;
                    g.DrawString(ht, homeF, text, new RectangleF(x, y + rh * 0.34f, hw + 20 * u, rh * 0.62f), fmtL);
                    if (hs != "") g.DrawString(hs, ampmF, sub, new RectangleF(x + hw - 4 * u, y + rh * 0.34f + homeF.GetHeight(g) * 0.55f, 60 * u, 20 * u), fmtL);
                    continue;
                }
                if (Dial)
                {
                    float d = (c.Style == 3 ? 44 : 36) * u * 1;
                    var dr = new RectangleF(x, y + (rh - d) / 2, d, d);
                    if (c.Style == 3) { DrawOrbit(g, dr, there, th); dr.Inflate(-6 * u, -6 * u); }
                    if (c.Style == 5) // galaxy: a soft accent halo behind each dial
                        foreach (var k in new[] { 6f, 3f }) using (var hb = new SolidBrush(Color.FromArgb(k > 4 ? 16 : 30, th.Accent))) g.FillEllipse(hb, RectangleF.Inflate(dr, k * u, k * u));
                    DrawDial(g, dr, there, th);
                    x += d + 12 * u;
                }
                else if (TwoLine) { }
                else
                {
                    // a small sun or moon dot
                    bool day = there.Hour >= 6 && there.Hour < 18;
                    float d = 8 * u;
                    using (var b = new SolidBrush(day ? Color.FromArgb(255, 196, 64) : Draw.Mix(th.Sub, th.Bg, 0.3f)))
                        g.FillEllipse(b, x, y + (rh - d) / 2, d, d);
                    x += d + 10 * u;
                }

                // time on the right
                string suffix;
                string t = TimeText(there, out suffix);
                float right = card.Right - pad;
                if (suffix != "")
                {
                    var sw = g.MeasureString(suffix, ampmF, 100, fmtR).Width;
                    g.DrawString(suffix, ampmF, sub, new RectangleF(right - sw, y + rh * 0.08f, sw, rh), fmtR);
                    right -= sw + 1 * u;
                }
                var tf = homeRow && homeF != null ? homeF : timeF;
                var tw = g.MeasureString(t, tf, 400, fmtR).Width;
                g.DrawString(t, tf, text, new RectangleF(right - tw, y, tw, rh), fmtR);
                right -= tw + 8 * u;

                // name and offset on the left
                string name = pl.Name == "" ? "Local" : pl.Name;
                if (TwoLine && c.Style == 2)
                {
                    // daylight: the city's 24 hours as a bar, daytime lit, with a glowing marker for now
                    float bh = 3.5f * u, by = y + rh - 11 * u, bx = x, bw = card.Right - pad - x;
                    g.DrawString(name, nameF, text, new RectangleF(x, y + rh * 0.02f, right - x, rh * 0.5f), fmtL);
                    g.DrawString(OffsetLine(g, local, there, right - x), subF, sub, new RectangleF(x, y + rh * 0.34f, right - x, rh * 0.4f), fmtL);
                    using (var pb = new SolidBrush(Color.FromArgb(70, th.Sub))) g.FillRectangle(pb, bx, by, bw, bh);
                    using (var pb = new SolidBrush(Color.FromArgb(200, 255, 196, 64))) g.FillRectangle(pb, bx + bw * 0.25f, by, bw * 0.5f, bh);
                    float mx = bx + bw * (float)((there.Hour + there.Minute / 60.0) / 24.0);
                    var mc = there.Hour >= 6 && there.Hour < 18 ? Color.FromArgb(255, 196, 64) : th.Accent; // amber by day, accent by night
                    using (var pb = new SolidBrush(Color.FromArgb(70, mc))) g.FillEllipse(pb, mx - 7 * u, by + bh / 2 - 7 * u, 14 * u, 14 * u);
                    using (var pb = new SolidBrush(th.Text)) g.FillEllipse(pb, mx - 3 * u, by + bh / 2 - 3 * u, 6 * u, 6 * u);
                }
                else if (c.Style == 4)
                {
                    // big type: the name small above the time, with a thin line that fills through the hour
                    g.DrawString(name.ToUpperInvariant(), subF, sub, new RectangleF(x, y + rh * 0.04f, right - x, rh * 0.3f), fmtL);
                    g.DrawString(OffsetText(local, there).Split('·').Last().Trim() + " · " + there.ToString("ddd"), subF, sub, new RectangleF(x, y + rh * 0.62f, right - x, rh * 0.3f), fmtL);
                    float ly = y + rh - 6 * u, lw = card.Right - pad - x;
                    using (var pb = new SolidBrush(Color.FromArgb(50, th.Sub))) g.FillRectangle(pb, x, ly, lw, 2 * u);
                    using (var pb = new SolidBrush(th.Accent)) g.FillRectangle(pb, x, ly, lw * (there.Minute * 60 + there.Second) / 3600f, 2 * u);
                }
                else if (c.ShowOffset && TwoLine)
                {
                    g.DrawString(name, nameF, text, new RectangleF(x, y + rh * 0.08f, right - x, rh / 2), fmtL);
                    g.DrawString(OffsetLine(g, local, there, right - x), subF, sub, new RectangleF(x, y + rh * 0.45f, right - x, rh / 2), fmtL);
                }
                else
                {
                    string extra = c.ShowOffset ? "  " + OffsetText(local, there).Split('·').Last().Trim() : "";
                    g.DrawString(name, nameF, text, new RectangleF(x, y, right - x, rh), fmtL);
                    if (extra != "")
                    {
                        var nw = g.MeasureString(name, nameF).Width;
                        g.DrawString(extra, subF, sub, new RectangleF(x + nw, y + 1 * u, Math.Max(0, right - x - nw), rh), fmtL);
                    }
                }
            }
            if (footer != "")
            {
                homeRow = false; text.Color = th.Text; sub.Color = th.Sub;
                using (var pen = new Pen(sig ? th.Text : th.Line, 1)) g.DrawLine(pen, sig ? card.X : card.X + pad, y, sig ? card.Right : card.Right - pad, y);
                if (sig) g.DrawString(footer.ToUpperInvariant(), ampmF, text, new RectangleF(card.X + pad, y, card.Width - pad * 2, 26 * u), fmtL);
                else g.DrawString(footer, subF, sub, new RectangleF(card.X + pad, y, card.Width - pad * 2, 26 * u), fmtL);
            }
        }
    }

    // A small analog face: light by day, dark by night, with the theme's accent as the second hand.
    // A ring of the city's 24 hours, noon at the top: the daytime half lit, with a glowing dot where it is now.
    void DrawOrbit(Graphics g, RectangleF r, DateTime t, Theme th)
    {
        var ring = r; ring.Inflate(-2 * u, -2 * u);
        using (var pen = new Pen(Color.FromArgb(90, th.Sub), 2.2f * u)) g.DrawEllipse(pen, ring);
        using (var pen = new Pen(Color.FromArgb(210, 255, 196, 64), 2.2f * u)) g.DrawArc(pen, ring, 180, 180);
        double a = ((t.Hour + t.Minute / 60.0) / 24.0 * 360 + 90) * Math.PI / 180;
        float cx = ring.X + ring.Width / 2 + (float)Math.Cos(a) * ring.Width / 2, cy = ring.Y + ring.Height / 2 + (float)Math.Sin(a) * ring.Height / 2;
        using (var b = new SolidBrush(Color.FromArgb(70, th.Accent))) g.FillEllipse(b, cx - 5 * u, cy - 5 * u, 10 * u, 10 * u);
        using (var b = new SolidBrush(th.Accent)) g.FillEllipse(b, cx - 2.6f * u, cy - 2.6f * u, 5.2f * u, 5.2f * u);
    }

    // Signal dial: an outline ring and ink hands, no face; ink on the accent block, the text colour elsewhere.
    void DrawSigDial(Graphics g, RectangleF r, DateTime t, Theme th)
    {
        Color ic = homeRow ? Theme.SigInk : th.Text;
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, rad = r.Width / 2;
        using (var pen = new Pen(ic, 1.8f * u)) g.DrawEllipse(pen, RectangleF.Inflate(r, -u, -u));
        Action<double, float, float> hand = (turns, len, w) =>
        {
            double a = turns * 2 * Math.PI;
            using (var pen = new Pen(ic, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, cx, cy, cx + (float)Math.Sin(a) * rad * len, cy - (float)Math.Cos(a) * rad * len);
        };
        hand((t.Hour % 12 + t.Minute / 60.0) / 12, 0.45f, 2.2f * u);
        hand((t.Minute + t.Second / 60.0) / 60, 0.7f, 1.6f * u);
        if (c.Seconds) using (var pen = new Pen(homeRow ? Theme.SigInk : th.Accent, 1 * u)) { double a = t.Second / 60.0 * 2 * Math.PI; g.DrawLine(pen, cx, cy, cx + (float)Math.Sin(a) * rad * 0.8f, cy - (float)Math.Cos(a) * rad * 0.8f); }
    }

    void DrawDial(Graphics g, RectangleF r, DateTime t, Theme th)
    {
        if (SigOn && c.Style != 3 && c.Style != 5) { DrawSigDial(g, r, t, th); return; }
        float h = t.Hour + t.Minute / 60f;
        // day 7–18, dusk/dawn blend over an hour on each side
        float dayness = h < 6 ? 0 : h < 7 ? h - 6 : h < 18 ? 1 : h < 19 ? 19 - h : 0;
        Color dayFace = th.Light ? Color.White : Color.FromArgb(236, 238, 244), nightFace = th.Light ? Color.FromArgb(40, 44, 56) : Color.FromArgb(52, 56, 70);
        Color face = Draw.Mix(nightFace, dayFace, dayness);
        Color ink = Draw.Mix(Color.FromArgb(236, 238, 244), Color.FromArgb(28, 30, 38), dayness);
        // terminal themes: a phosphor outline, lit a little by day
        if (th.Term) { face = Draw.Mix(th.Bg, th.Text, 0.06f + 0.12f * dayness); ink = th.Text; }

        using (var b = new SolidBrush(face)) g.FillEllipse(b, r);
        using (var pen = new Pen(th.Term ? th.Sub : th.Line, th.Term ? 1.2f * u : 1)) g.DrawEllipse(pen, r);

        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, rad = r.Width / 2;
        using (var pen = new Pen(Color.FromArgb(110, ink), 1.2f * u))
            for (int i = 0; i < 12; i += 3)
            {
                double a = i * Math.PI / 6;
                g.DrawLine(pen, cx + (float)Math.Sin(a) * rad * 0.78f, cy - (float)Math.Cos(a) * rad * 0.78f,
                                cx + (float)Math.Sin(a) * rad * 0.9f, cy - (float)Math.Cos(a) * rad * 0.9f);
            }

        Action<double, float, float, Color> hand = (turns, len, w, col) =>
        {
            double a = turns * 2 * Math.PI;
            using (var pen = new Pen(col, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, cx, cy, cx + (float)Math.Sin(a) * rad * len, cy - (float)Math.Cos(a) * rad * len);
        };
        hand((t.Hour % 12 + t.Minute / 60.0) / 12, 0.5f, 2.4f * u, ink);
        hand((t.Minute + t.Second / 60.0) / 60, 0.74f, 1.8f * u, ink);
        if (c.Seconds && c.Style == 5) hand(t.Second / 60.0, 0.8f, 3.4f * u, Color.FromArgb(55, th.Accent)); // soft glow under the seconds hand
        if (c.Seconds) hand(t.Second / 60.0, 0.8f, 1 * u, th.Accent);
        using (var b = new SolidBrush(c.Seconds ? th.Accent : ink)) g.FillEllipse(b, cx - 2 * u, cy - 2 * u, 4 * u, 4 * u);
    }

    // ---- menu
    ToolStripMenuItem Item(string text, bool check, Action click)
    {
        var it = new ToolStripMenuItem(text) { Checked = check };
        it.Click += (s, e) => click();
        return it;
    }

    // ---- alarms, timers, stopwatch, focus, meeting planner
    string FooterText(DateTime nowUtc)
    {
        var parts = new List<string>();
        var now = DateTime.Now;
        if (focus.Active) parts.Add(focus.Name + " " + Dur.Span(focus.Remaining(now)) + (focus.Running ? "" : " (paused)"));
        var next = timers.OrderBy(t => t.End).FirstOrDefault();
        if (next != null) parts.Add("Timer " + Dur.Span(next.End - now) + (timers.Count > 1 ? " +" + (timers.Count - 1) : ""));
        if (watch.Running) parts.Add("Stopwatch " + Dur.Span(watch.Elapsed(now)));
        if (c.ShowNext) { var n = NextUp.Text(NextUp.Read(), now, c.Use24h); if (n != null) parts.Add("Next: " + n); }
        return string.Join("  ·  ", parts);
    }

    bool Fast { get { return c.Seconds || timers.Count > 0 || focus.Running || watch.Running; } }

    void Notify(string title, string text)
    {
        try { tray.ShowBalloonTip(8000, title, text, ToolTipIcon.None); } catch { }
        System.Media.SystemSounds.Asterisk.Play();
    }

    // Alarms due this minute, timers that have run out and focus phases that have ended.
    void CheckTools()
    {
        if (Program.Demo) return;
        var now = DateTime.Now;
        var list = Alarms.Parse(c.Alarms);
        var due = Alarms.Due(list, now, firedAlarms);
        if (due.Count > 0) { c.Alarms = Alarms.Join(list); c.Save(); foreach (var a in due) RingAlarm(a); RefreshTools("Alarms"); }
        foreach (var t in timers.Where(t => t.End <= now).ToList())
        {
            timers.Remove(t);
            Notify("Timer finished", t.Name != "" ? t.Name : "Your timer is done.");
            RefreshTools("Timer");
        }
        int ended;
        if (focus.Tick(now, c.FocusMin, c.ShortMin, c.LongMin, out ended))
        {
            Notify(ended == 0 ? "Focus session done" : "Break over", ended == 0 ? (focus.Phase == 2 ? "Time for a long break: " + c.LongMin + " minutes." : "Time for a break: " + c.ShortMin + " minutes.") : "Back to focus: " + c.FocusMin + " minutes.");
            RefreshTools("Focus");
        }
    }

    void RingAlarm(Alarm a)
    {
        string time = DateTime.Today.AddHours(a.Hour).AddMinutes(a.Minute).ToString(c.Use24h ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
        var f = new AlarmForm(time, a.Label, () =>
        {
            var soon = DateTime.Now.AddMinutes(5); // snooze: a one-off alarm five minutes on
            var l = Alarms.Parse(c.Alarms);
            l.Add(new Alarm { Hour = soon.Hour, Minute = soon.Minute, Days = 0, Label = a.Label == "" ? "Snoozed" : a.Label });
            c.Alarms = Alarms.Join(l); c.Save(); RefreshTools("Alarms");
        });
        f.Show();
    }

    void RefreshTools(string page) { if (tools != null && !tools.IsDisposed) tools.Invalidate(); }
    internal void Started() { Tick(); Render(true); }
    internal void ToolsShot(string path) { if (tools != null) tools.Shot(path); }
    internal Settings Cfg { get { return c; } }
    internal List<RunningTimer> Timers { get { return timers; } }
    internal Pomodoro Focus { get { return focus; } }
    internal Watch Watch { get { return watch; } }

    // Alarms and timers…: its own window, in the Signal layout.
    public void ShowTools(string page = null)
    {
        if (tools != null && !tools.IsDisposed) { tools.Activate(); if (page != null) tools.SetPage(page); return; }
        tools = new ToolsForm(this, page);
        tools.FormClosed += (s, e) => tools = null;
        tools.Show();
    }

    void Changed() { c.Save(); Tick(); Render(true); }

    KinetikSuite.SettingsWindow settings;

    // Settings…: this app's own pages, then the Look, Placement, General and About pages every Kinetik widget shares.
    public void ShowSettings(string page = null)
    {
        if (settings != null && !settings.IsDisposed) { settings.Activate(); if (page != null) settings.ShowPage(page); return; }
        var pages = new List<KinetikSuite.SettingsWindow.Page>
        {
            new KinetikSuite.SettingsWindow.Page { Name = "Clocks", Glyph = "clock", Sub = "The places shown, and how their times look.", Build = b =>
            {
                b.Section("Places");
                var places = c.List;
                for (int i = 0; i < places.Count; i++)
                {
                    int idx = i; var p = places[i];
                    Action<List<Place>> apply = l => { c.List = l; Changed(); b.Refresh(); };
                    var buttons = new List<KinetikSuite.FlatButton>
                    {
                        b.Button("Rename…", () => { var n = Prompt("Rename", "Name shown on the clock:", p.Name); if (n == null) return; var l = c.List; l[idx].Name = n.Trim(); apply(l); }),
                    };
                    if (idx > 0) buttons.Add(b.Small("↑", () => { var l = c.List; var x = l[idx]; l.RemoveAt(idx); l.Insert(idx - 1, x); apply(l); }));
                    if (idx < places.Count - 1) buttons.Add(b.Small("↓", () => { var l = c.List; var x = l[idx]; l.RemoveAt(idx); l.Insert(idx + 1, x); apply(l); }));
                    buttons.Add(b.Button("Remove", () => { var l = c.List; l.RemoveAt(idx); apply(l); }));
                    b.Buttons(p.Name == "" ? "Local" : p.Name, p.Zone == "" ? "This PC's time zone" : p.Tz.DisplayName, buttons.ToArray());
                }
                b.Buttons("Add a place", "Any city or time zone", b.Button("Add…", () => { AddPlace(); b.Refresh(); }, true));
                b.Section("Style");
                b.Choice("Style", null, StyleNames, c.Style, v => { c.Style = v; Changed(); }, 140);
                b.Switch("24-hour time", null, c.Use24h, v => { c.Use24h = v; Changed(); });
                b.Switch("Show seconds", null, c.Seconds, v => { c.Seconds = v; Changed(); });
                b.Switch("Show time difference", "How far ahead or behind each place is", c.ShowOffset, v => { c.ShowOffset = v; Changed(); });
                b.Switch("Next calendar event", "A line under the clocks, from Kinetik Calendar", c.ShowNext, v => { c.ShowNext = v; Changed(); });
                b.Buttons("Windows date and time", "Your own time zone and clock sync", b.Button("Open", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:dateandtime") { UseShellExecute = true }); } catch { } }));
            } },
        };
        pages.AddRange(Common().ForSettings().Pages());
        settings = new KinetikSuite.SettingsWindow("Kinetik Clock", Program.Version, pages, page);
        settings.Show();
    }

    // The look, placement, startup and backup options, shared word for word with the other Kinetik apps.
    CommonMenu Common()
    {
        return new CommonMenu
        {
            Title = "Kinetik Clock", Version = Program.Version,
            OpenSettings = () => ShowSettings(),
            OpenTheme = () =>
            {
                if (picker != null && !picker.IsDisposed) { picker.Activate(); return; }
                picker = new ThemePicker(c.ThemeName, n => { c.ThemeName = n; Changed(); });
                picker.Show();
            },
            Scale = () => c.Scale, SetScale = v => { c.Scale = v; Changed(); },
            Widths = new[] { 240, 300, 360 }, CardWidth = () => c.Width, SetCardWidth = v => { c.Width = v; Changed(); },
            FontName = () => c.FontName, SetFontName = v => { c.FontName = v; Changed(); },
            Opacity = () => c.Opacity, SetOpacity = v => { c.Opacity = v; Changed(); },
            Layer = () => c.Layer, SetLayer = SetLayer,
            Locked = () => c.Locked, SetLocked = v => { c.Locked = v; Changed(); },
            ClickThrough = () => c.ClickThrough, SetClickThrough = v => { c.ClickThrough = v; Changed(); },
            Snap = () => c.Snap, SetSnap = v => { c.Snap = v; Changed(); },
            RunAtStartup = () => Startup.IsOn, SetRunAtStartup = Startup.Set,
            BackUp = () => { c.Save(); Backup.SaveNow(); }, Restore = Backup.RestoreNow, LastBackup = () => Backup.SavedText,
            Exit = () => { tray.Visible = false; Application.Exit(); },
        };
    }

    void BuildMenu()
    {
        var old = menu.Items.Cast<ToolStripItem>().ToList();
        menu.Items.Clear();
        foreach (var it in old) it.Dispose(); // a cleared submenu that was shown keeps its window otherwise
        menu.Items.Add(Item("Add a place…", false, AddPlace));
        menu.Items.Add(Item("Alarms and timers…", false, () => ShowTools(null)));

        var places = c.List;
        if (places.Count > 0)
        {
            var edit = new ToolStripMenuItem("Places");
            for (int i = 0; i < places.Count; i++)
            {
                int idx = i;
                var p = places[i];
                var it = new ToolStripMenuItem((p.Name == "" ? "Local" : p.Name) + "   " + (p.Zone == "" ? "(this PC)" : p.Tz.DisplayName));
                it.DropDownItems.Add(Item("Rename…", false, () =>
                {
                    var n = Prompt("Rename", "Name shown on the clock:", p.Name);
                    if (n == null) return;
                    var l = c.List; l[idx].Name = n.Trim(); c.List = l; Changed();
                }));
                if (idx > 0) it.DropDownItems.Add(Item("Move up", false, () => { var l = c.List; var x = l[idx]; l.RemoveAt(idx); l.Insert(idx - 1, x); c.List = l; Changed(); }));
                if (idx < places.Count - 1) it.DropDownItems.Add(Item("Move down", false, () => { var l = c.List; var x = l[idx]; l.RemoveAt(idx); l.Insert(idx + 1, x); c.List = l; Changed(); }));
                it.DropDownItems.Add(Item("Remove", false, () => { var l = c.List; l.RemoveAt(idx); c.List = l; Changed(); }));
                edit.DropDownItems.Add(it);
            }
            menu.Items.Add(edit);
        }
        menu.Items.Add(new ToolStripSeparator());

        var style = new ToolStripMenuItem("Style");
        for (int i = 0; i < StyleNames.Length; i++) { int v = i; style.DropDownItems.Add(Item(StyleNames[i], c.Style == v, () => { c.Style = v; Changed(); })); }
        style.DropDownItems.Add(new ToolStripSeparator());
        style.DropDownItems.Add(Item("24-hour time", c.Use24h, () => { c.Use24h = !c.Use24h; Changed(); }));
        style.DropDownItems.Add(Item("Show seconds", c.Seconds, () => { c.Seconds = !c.Seconds; Changed(); }));
        style.DropDownItems.Add(Item("Show time difference", c.ShowOffset, () => { c.ShowOffset = !c.ShowOffset; Changed(); }));
        menu.Items.Add(style);

        menu.Items.Add(Item("Windows date and time settings", false, () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:dateandtime") { UseShellExecute = true }); } catch { } }));
        menu.Items.Add(new ToolStripSeparator());
        Common().AddAll(menu.Items);
    }

    // Changing the window's layer needs a fresh window handle, since TOPMOST is a creation style.
    void SetLayer(int l)
    {
        c.Layer = layer = l; c.Save();
        RecreateHandle();
        lastKey = null;
        Render(true);
    }

    void AddPlace()
    {
        using (var dlg = new PlaceDialog())
            if (dlg.ShowDialog() == DialogResult.OK && dlg.Result != null)
            {
                var l = c.List; l.Add(dlg.Result); c.List = l; Changed();
            }
    }

    internal static string Prompt(string title, string label, string value)
    {
        using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(340, 110), BackColor = Color.FromArgb(27, 31, 44), ForeColor = Color.FromArgb(232, 236, 244), Font = new Font("Segoe UI", 9.5f), TopMost = true })
        {
            var lb = new Label { Text = label, Left = 12, Top = 12, AutoSize = true };
            var tb = new TextBox { Text = value, Left = 12, Top = 36, Width = 316, BackColor = Color.FromArgb(40, 47, 66), ForeColor = f.ForeColor, BorderStyle = BorderStyle.FixedSingle };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 172, Top = 72, Width = 75, FlatStyle = FlatStyle.Flat };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 253, Top = 72, Width = 75, FlatStyle = FlatStyle.Flat };
            f.Controls.AddRange(new Control[] { lb, tb, ok, cancel });
            f.AcceptButton = ok; f.CancelButton = cancel;
            return f.ShowDialog() == DialogResult.OK ? tb.Text : null;
        }
    }
}

// ======================================================================= Alarms and timers window (the Signal layout of Kinetik Notes and Calendar)
// One painted window: a header, a left list of tools, the page, and a right rail with what rings next and what is running.
class ToolsForm : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

    static readonly string[] Keys = { "Alarms", "Timer", "Stopwatch", "Focus", "Meeting" };
    static readonly string[] Titles = { "Alarms", "Timer", "Stopwatch", "Focus", "Meeting planner" };
    static readonly int[] DayBits = { 1, 2, 3, 4, 5, 6, 0 }; // Monday first; bit 0 of Alarm.Days is Sunday

    readonly ClockForm app;
    Settings c { get { return app.Cfg; } }
    string page = "Alarms";
    float S = 1, scroll, maxScroll;
    Theme th = Theme.All[0];
    string capKey;
    RectangleF contentR;
    readonly List<Tuple<RectangleF, Action, bool>> hits = new List<Tuple<RectangleF, Action, bool>>(); // area, click, on the scrolled page
    bool inPage;
    readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
    readonly SolidBrush br = new SolidBrush(Color.White);
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 100 };
    static readonly StringFormat Fl = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
    static readonly StringFormat Fr = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
    static readonly StringFormat Fc = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    public ToolsForm(ClockForm app, string startPage)
    {
        this.app = app;
        if (startPage != null && Array.IndexOf(Keys, startPage) >= 0) page = startPage;
        Text = "Kinetik Clock: alarms and timers";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        S = DeviceDpi / 96f;
        ClientSize = new Size((int)(1240 * S), (int)(760 * S));
        MinimumSize = new Size((int)(900 * S), (int)(560 * S));
        DoubleBuffered = true; ResizeRedraw = true;
        tick.Tick += (s, e) => { if (Visible) Invalidate(); };
        tick.Start();
    }

    public void SetPage(string key) { if (Array.IndexOf(Keys, key) >= 0) { page = key; scroll = 0; Invalidate(); } }

    public void Shot(string path) { using (var b = new Bitmap(Width, Height)) { DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(path, ImageFormat.Png); } }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tick.Dispose(); foreach (var f in fonts.Values) f.Dispose(); fonts.Clear(); br.Dispose(); }
        base.Dispose(disposing);
    }

    // ---- drawing helpers
    Font F(float px, bool bold = false)
    {
        var k = "t" + px + bold + S;
        Font f; if (!fonts.TryGetValue(k, out f)) fonts[k] = f = new Font(Draw.Family, px * S, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    Font D(float px)
    {
        var k = "d" + px + S + th.Run;
        Font f;
        if (!fonts.TryGetValue(k, out f))
        {
            bool run = th.Run && Draw.HasFont("Bahnschrift");
            string fam = run ? "Bahnschrift" : Draw.HasFont("Impact") ? "Impact" : Draw.Family;
            fonts[k] = f = new Font(fam, (run ? px * 0.9f : px) * S, run || fam == Draw.Family ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
        return f;
    }

    Color Ink { get { return Theme.SigInk; } }
    Color Dim(Color c0, float t) { return Draw.Mix(c0, th.Bg, t); }

    void Txt(Graphics g, string s, Font f, Color col, RectangleF r, StringFormat fmt) { br.Color = col; g.DrawString(s, f, br, r, fmt); }
    void Box(Graphics g, RectangleF r, Color col) { br.Color = col; g.FillRectangle(br, r); }
    void Outline(Graphics g, RectangleF r, Color col, float w = 1) { using (var p = new Pen(col, w * S)) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height); }
    void Hline(Graphics g, float x0, float x1, float y, Color col, float w = 1) { using (var p = new Pen(col, w * S)) g.DrawLine(p, x0, y, x1, y); }
    void Hit(RectangleF r, Action a) { hits.Add(Tuple.Create(r, a, inPage)); }
    float W(float px) { return px * S; }

    // Small spaced-out label.
    void Label(Graphics g, string s, float x, float y, float w, Color col) { Txt(g, s.ToUpperInvariant(), F(11, true), col, new RectangleF(x, y, w, 16 * S), Fl); }

    // Outlined (or filled) button; kind 0 ink outline, 1 accent outline, 2 filled ink, 3 filled accent.
    RectangleF Btn(Graphics g, string text, float x, float y, float w, float h, int kind, Action click)
    {
        var r = new RectangleF(x, y, w, h);
        Color line = kind == 1 ? th.Label : th.Text;
        if (kind == 2) Box(g, r, th.Text); else if (kind == 3) Box(g, r, th.Accent); else Outline(g, r, line, 1);
        Txt(g, text, F(13, true), kind == 2 ? th.Bg : kind == 3 ? Ink : line, r, Fc);
        if (click != null) Hit(r, click);
        return r;
    }

    // Section heading: display type with a ruled line, count or note at the right.
    float Sec(Graphics g, string title, string right, float x, float y, float w)
    {
        Txt(g, title.ToUpperInvariant(), D(20), th.Text, new RectangleF(x, y, w * 0.7f, 26 * S), Fl);
        if (right != null) Txt(g, right, F(12), th.Sub, new RectangleF(x, y, w, 26 * S), Fr);
        Hline(g, x, x + w, y + 27 * S, th.Text, 2);
        return y + 36 * S;
    }

    string Clock(DateTime t) { return c.Use24h ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : t.ToString("h:mm", CultureInfo.InvariantCulture); }
    string Ampm(DateTime t) { return c.Use24h ? "" : t.Hour < 12 ? "AM" : "PM"; }

    void SetTheme()
    {
        th = Theme.Get(c.ThemeName);
        var key = th.Name + th.Bg.ToArgb() + th.Text.ToArgb();
        if (key == capKey || !IsHandleCreated) return;
        capKey = key;
        try
        {
            int dark = th.Light ? 0 : 1, cap = th.Bg.R | (th.Bg.G << 8) | (th.Bg.B << 16), txt = th.Text.R | (th.Text.G << 8) | (th.Text.B << 16);
            DwmSetWindowAttribute(Handle, 20, ref dark, 4); DwmSetWindowAttribute(Handle, 35, ref cap, 4); DwmSetWindowAttribute(Handle, 36, ref txt, 4); DwmSetWindowAttribute(Handle, 34, ref cap, 4);
        }
        catch { }
    }

    // The next alarm to ring: when, and which.
    static DateTime? NextAlarm(List<Alarm> list, DateTime now, out Alarm which)
    {
        which = null; DateTime? best = null;
        foreach (var a in list)
        {
            if (!a.On) continue;
            for (int d = 0; d < 8; d++)
            {
                var t = now.Date.AddDays(d).AddHours(a.Hour).AddMinutes(a.Minute);
                if (t <= now) continue;
                if (a.Days != 0 && (a.Days >> (int)t.DayOfWeek & 1) == 0) continue;
                if (best == null || t < best) { best = t; which = a; }
                break;
            }
        }
        return best;
    }

    // ---- painting
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        SetTheme();
        hits.Clear();
        int ti = Array.IndexOf(Keys, page);
        float Wd = ClientSize.Width, Ht = ClientSize.Height, hdr = 46 * S, navW = 200 * S, railW = 300 * S;
        g.Clear(th.Bg);
        var now = DateTime.Now;

        // header
        Box(g, new RectangleF(22 * S, (hdr - 24 * S) / 2, 24 * S, 24 * S), th.Accent);
        Txt(g, "K", D(18), Ink, new RectangleF(22 * S, (hdr - 24 * S) / 2 + 1 * S, 24 * S, 24 * S), Fc);
        var tw = g.MeasureString("KINETIK CLOCK", F(13, true)).Width;
        Txt(g, "KINETIK CLOCK", F(13, true), th.Text, new RectangleF(58 * S, 0, 200 * S, hdr), Fl);
        Txt(g, "v" + Program.Version, F(12), th.Sub, new RectangleF(58 * S + tw + 4 * S, 0, 100 * S, hdr), Fl);
        Hline(g, 0, Wd, hdr, th.Line);

        // left list
        Hline(g, navW, navW, hdr, th.Line); using (var p = new Pen(th.Line, 1)) g.DrawLine(p, navW, hdr, navW, Ht);
        Txt(g, "Tools", F(12), th.Sub, new RectangleF(22 * S, hdr + 14 * S, 150 * S, 20 * S), Fl);
        var alarms = Alarms.Parse(c.Alarms);
        for (int i = 0; i < Keys.Length; i++)
        {
            var r = new RectangleF(12 * S, hdr + 40 * S + i * 35 * S, navW - 24 * S, 32 * S);
            bool on = i == ti; string cnt = i == 0 ? alarms.Count.ToString() : i == 1 && app.Timers.Count > 0 ? app.Timers.Count.ToString() : "";
            if (on) Box(g, r, th.Accent);
            Txt(g, Titles[i], F(14, on), on ? Ink : th.Text, new RectangleF(r.X + 10 * S, r.Y, r.Width - 40 * S, r.Height), Fl);
            Txt(g, cnt, F(13, on), on ? Ink : th.Sub, new RectangleF(r.X, r.Y, r.Width - 10 * S, r.Height), Fr);
            string k = Keys[i]; Hit(r, () => SetPage(k));
        }
        Hline(g, 12 * S, navW - 12 * S, Ht - 92 * S, th.Line);
        var lk = new RectangleF(12 * S, Ht - 84 * S, navW - 24 * S, 32 * S); var pl = new RectangleF(12 * S, Ht - 50 * S, navW - 24 * S, 32 * S);
        Txt(g, "Look", F(14), th.Text, new RectangleF(lk.X + 10 * S, lk.Y, lk.Width, lk.Height), Fl); Hit(lk, () => app.ShowSettings("Look"));
        Txt(g, "Places", F(14), th.Text, new RectangleF(pl.X + 10 * S, pl.Y, pl.Width, pl.Height), Fl); Hit(pl, () => app.ShowSettings("Clocks"));

        // page header
        float mx = navW + 24 * S, mw = Wd - navW - railW - 48 * S, my = hdr + 12 * S;
        string big; Action act = null; string actText = null;
        switch (page)
        {
            case "Alarms": big = alarms.Count.ToString(); actText = "+ New alarm"; act = NewAlarm; break;
            case "Timer": big = app.Timers.Count.ToString(); actText = "+ Custom timer"; act = CustomTimer; break;
            case "Stopwatch": big = app.Watch.Laps.Count.ToString(); break;
            case "Focus": big = ((int)Math.Ceiling(Math.Max(0, (app.Focus.Active ? app.Focus.Remaining(now) : Pomodoro.Length(app.Focus.Phase, c.FocusMin, c.ShortMin, c.LongMin)).TotalMinutes))).ToString(); break;
            default: big = ""; break;
        }
        string sub = (ti + 1).ToString("00") + " / " + Keys[ti].ToUpperInvariant() + (page == "Focus" ? " · ROUND " + (app.Focus.Phase == 0 ? app.Focus.Done % 4 + 1 : Math.Max(1, app.Focus.Done % 4 == 0 ? 4 : app.Focus.Done % 4)) + " OF 4" : "");
        float bigW = 0;
        if (big != "") { bigW = g.MeasureString(big, D(100)).Width - 12 * S; Txt(g, big, D(100), th.Text, new RectangleF(mx - 6 * S, my - 8 * S, bigW + 20 * S, 100 * S), Fl); }
        float tx = mx + bigW + (big != "" ? 14 * S : 0);
        Txt(g, sub, F(11, true), th.Label, new RectangleF(tx, my + 50 * S, mw, 16 * S), Fl);
        Txt(g, Titles[ti].ToUpperInvariant(), D(34), th.Text, new RectangleF(tx, my + 62 * S, mw, 44 * S), Fl);
        if (act != null) Btn(g, actText, mx + mw - 140 * S, my + 62 * S, 140 * S, 34 * S, 1, act);
        float ruleY = my + 106 * S;
        Box(g, new RectangleF(mx, ruleY, mw, 5 * S), th.Text);

        // page body, scrolled and clipped
        contentR = new RectangleF(mx, ruleY + 8 * S, mw, Ht - ruleY - 8 * S);
        var save = g.Save();
        g.SetClip(contentR); inPage = true;
        float y = contentR.Y + 6 * S - scroll;
        float end;
        switch (page)
        {
            case "Alarms": end = PageAlarms(g, alarms, mx, y, mw); break;
            case "Timer": end = PageTimer(g, mx, y, mw); break;
            case "Stopwatch": end = PageStopwatch(g, mx, y, mw); break;
            case "Focus": end = PageFocus(g, mx, y, mw, now); break;
            default: end = PageMeeting(g, mx, y, mw); break;
        }
        maxScroll = Math.Max(0, end + scroll - contentR.Bottom + 16 * S);
        if (scroll > maxScroll) scroll = maxScroll;
        g.Restore(save); inPage = false;

        // right rail
        using (var p = new Pen(th.Line, 1)) g.DrawLine(p, Wd - railW, hdr, Wd - railW, Ht);
        Rail(g, alarms, Wd - railW + 20 * S, hdr + 18 * S, railW - 40 * S, now);
    }

    void Rail(Graphics g, List<Alarm> alarms, float x, float y, float w, DateTime now)
    {
        Alarm which; var next = NextAlarm(alarms, now, out which);
        Label(g, next == null ? "Next rings" : "Next rings · " + Clock(next.Value) + " " + Ampm(next.Value), x, y, w, th.Sub);
        var card = new RectangleF(x, y + 24 * S, w, 104 * S);
        Box(g, card, th.Accent); Box(g, new RectangleF(card.X, card.Y, card.Width, 5 * S), th.Text);
        if (next != null)
        {
            var left = next.Value - now;
            Txt(g, (which.Label == "" ? "ALARM" : which.Label.ToUpperInvariant()) + " · IN", F(11, true), Ink, new RectangleF(card.X + 12 * S, card.Y + 12 * S, card.Width - 24 * S, 16 * S), Fl);
            string t = left.TotalHours >= 1 ? (int)left.TotalHours + ":" + left.Minutes.ToString("00") + ":" + left.Seconds.ToString("00") : left.Minutes.ToString("00") + ":" + left.Seconds.ToString("00");
            Txt(g, t, D(54), Ink, new RectangleF(card.X + 10 * S, card.Y + 26 * S, card.Width - 20 * S, 60 * S), Fl);
            float frac = (float)Math.Max(0, Math.Min(1, 1 - left.TotalHours / 24.0));
            Box(g, new RectangleF(card.X + 12 * S, card.Bottom - 16 * S, card.Width - 24 * S, 6 * S), Color.FromArgb(60, 0, 0, 0));
            Box(g, new RectangleF(card.X + 12 * S, card.Bottom - 16 * S, (card.Width - 24 * S) * frac, 6 * S), Ink);
        }
        else Txt(g, "NO ALARM SET", D(26), Ink, new RectangleF(card.X + 12 * S, card.Y + 20 * S, card.Width - 24 * S, 60 * S), Fl);

        var running = new List<KeyValuePair<string, string>>();
        foreach (var t in app.Timers.OrderBy(t => t.End)) running.Add(new KeyValuePair<string, string>(t.Name, Dur.Span(t.End - now)));
        if (app.Focus.Active) running.Add(new KeyValuePair<string, string>(app.Focus.Name + (app.Focus.Running ? "" : " (paused)"), Dur.Span(app.Focus.Remaining(now))));
        if (app.Watch.Running) running.Add(new KeyValuePair<string, string>("Stopwatch", Dur.Span(app.Watch.Elapsed(now))));
        float ry = Sec(g, "Running", running.Count.ToString(), x, card.Bottom + 16 * S, w);
        if (running.Count == 0) { Txt(g, "Nothing running.", F(12), th.Sub, new RectangleF(x, ry, w, 24 * S), Fl); ry += 30 * S; }
        foreach (var kv in running.Take(5))
        {
            Txt(g, kv.Key, F(13), th.Text, new RectangleF(x, ry, w - 70 * S, 30 * S), Fl);
            Txt(g, kv.Value, D(19), th.Text, new RectangleF(x, ry, w, 30 * S), Fr);
            Hline(g, x, x + w, ry + 31 * S, th.Line); ry += 32 * S;
        }
        var ev = NextUp.Read();
        ry = Sec(g, "Next event", "Calendar", x, ry + 14 * S, w);
        if (ev != null && ev.Start > now)
        {
            Txt(g, ev.Title, F(13), th.Text, new RectangleF(x, ry, w - 70 * S, 30 * S), Fl);
            Txt(g, Clock(ev.Start) + Ampm(ev.Start).ToLowerInvariant(), D(19), th.Text, new RectangleF(x, ry, w, 30 * S), Fr);
        }
        else Txt(g, "Nothing coming up.", F(12), th.Sub, new RectangleF(x, ry, w, 24 * S), Fl);
    }

    // ---- pages (each returns the y below its last row)
    float PageAlarms(Graphics g, List<Alarm> list, float x, float y, float w)
    {
        if (list.Count == 0) { Txt(g, "No alarms yet. Add one with + New alarm.", F(13), th.Sub, new RectangleF(x, y, w, 30 * S), Fl); y += 40 * S; }
        for (int i = 0; i < list.Count; i++)
        {
            int idx = i; var a = list[i]; float rh = 62 * S;
            var when = DateTime.Today.AddHours(a.Hour).AddMinutes(a.Minute);
            Color tc = a.On ? th.Text : Dim(th.Text, 0.62f), sc = a.On ? th.Sub : Dim(th.Sub, 0.55f);
            Txt(g, (i + 1).ToString("00"), F(12), th.Sub, new RectangleF(x, y, 26 * S, rh), Fl);
            string tm = Clock(when); var tmW = g.MeasureString(tm, D(40)).Width - 8 * S;
            Txt(g, tm, D(40), tc, new RectangleF(x + 28 * S, y - 2 * S, tmW + 20 * S, rh), Fl);
            Txt(g, Ampm(when), F(12, true), sc, new RectangleF(x + 28 * S + tmW + 4 * S, y + 10 * S, 30 * S, rh), Fl);
            Hit(new RectangleF(x + 28 * S, y, 150 * S, rh), () => EditTime(idx));
            // from the right: remove, switch, day chips
            float xr = x + w;
            var rm = new RectangleF(xr - 22 * S, y + (rh - 22 * S) / 2, 22 * S, 22 * S);
            Txt(g, "✕", F(13), th.Sub, rm, Fc); Hit(rm, () => Edit(idx, null, true));
            var sw = new RectangleF(rm.X - 12 * S - 36 * S, y + (rh - 18 * S) / 2, 36 * S, 18 * S);
            if (a.On) Box(g, sw, th.Accent); else Outline(g, sw, th.Text);
            Box(g, new RectangleF(a.On ? sw.Right - 15 * S : sw.X + 3 * S, sw.Y + 3 * S, 12 * S, 12 * S), a.On ? Ink : th.Text);
            Hit(sw, () => Edit(idx, al => al.On = !al.On));
            float cx = sw.X - 16 * S - 7 * 23 * S;
            string[] ln = { "M", "T", "W", "T", "F", "S", "S" };
            for (int d = 0; d < 7; d++)
            {
                int bit = DayBits[d]; bool onDay = (a.Days >> bit & 1) == 1;
                var cr = new RectangleF(cx + d * 23 * S, y + (rh - 20 * S) / 2, 20 * S, 20 * S);
                if (onDay) Box(g, cr, a.On ? th.Text : Dim(th.Text, 0.6f)); else Outline(g, cr, th.Line);
                Txt(g, ln[d], F(10, true), onDay ? th.Bg : th.Sub, cr, Fc);
                Hit(cr, () => Edit(idx, al => al.Days ^= 1 << bit));
            }
            float lx = x + 28 * S + Math.Max(150 * S, tmW + 44 * S) + 6 * S;
            var lr = new RectangleF(lx, y + 10 * S, cx - lx - 12 * S, 22 * S);
            Txt(g, a.Label == "" ? "Alarm" : a.Label, F(15, true), tc, lr, Fl); Hit(lr, () => RenameAlarm(idx));
            var dr = new RectangleF(lx, y + 32 * S, cx - lx - 12 * S, 20 * S);
            Txt(g, Alarms.DaysText(a.Days) + (a.On ? "" : " · off"), F(12), sc, dr, Fl); Hit(dr, () => Edit(idx, al => al.Days = Alarms.NextRepeat(al.Days)));
            Hline(g, x, x + w, y + rh, th.Line); y += rh;
        }
        Txt(g, "Click a time or label to change it, a day to switch it, or the days text to cycle every day, weekdays, weekends, once. An alarm opens a window you can snooze for five minutes or dismiss, and plays a sound until you do. Alarms ring while Kinetik Clock is running.",
            F(12), th.Sub, new RectangleF(x, y + 14 * S, w, 60 * S), new StringFormat());
        return y + 80 * S;
    }

    float PageTimer(Graphics g, float x, float y, float w)
    {
        y = Sec(g, "Start a timer", "Click one to start", x, y, w);
        float bw = (w - 5 * 8 * S - 3 * S) / 6;
        int[] mins = { 1, 5, 10, 15, 30, 60 };
        for (int i = 0; i < 6; i++)
        {
            int m = mins[i]; var r = new RectangleF(x + i * (bw + 8 * S), y, bw, 52 * S);
            Outline(g, r, th.Text, 1.5f);
            Txt(g, m.ToString(), D(26), th.Text, new RectangleF(r.X, r.Y + 2 * S, r.Width, 34 * S), Fc);
            Txt(g, "MIN", F(10, true), th.Sub, new RectangleF(r.X, r.Y + 34 * S, r.Width, 14 * S), Fc);
            Hit(r, () => StartTimer(TimeSpan.FromMinutes(m)));
        }
        y += 74 * S;
        y = Sec(g, "Running", app.Timers.Count.ToString(), x, y, w);
        if (app.Timers.Count == 0) { Txt(g, "Nothing running. Timers count down on the clock, too.", F(13), th.Sub, new RectangleF(x, y, w, 30 * S), Fl); y += 36 * S; }
        var now = DateTime.Now;
        foreach (var t in app.Timers.OrderBy(t => t.End).ToList())
        {
            var tt = t; float rh = 56 * S;
            Txt(g, t.Name, F(15, true), th.Text, new RectangleF(x, y + 6 * S, w - 200 * S, 24 * S), Fl);
            Txt(g, "Ends " + t.End.ToString(c.Use24h ? "HH:mm:ss" : "h:mm:ss tt", CultureInfo.InvariantCulture), F(12), th.Sub, new RectangleF(x, y + 30 * S, w - 200 * S, 20 * S), Fl);
            Txt(g, Dur.Span(t.End - now), D(36), th.Text, new RectangleF(x, y, w - 40 * S, rh), Fr);
            var rm = new RectangleF(x + w - 22 * S, y + (rh - 22 * S) / 2, 22 * S, 22 * S);
            Txt(g, "✕", F(13), th.Sub, rm, Fc); Hit(rm, () => { app.Timers.Remove(tt); app.Started(); Invalidate(); });
            Hline(g, x, x + w, y + rh, th.Line); y += rh;
        }
        return y;
    }

    float PageStopwatch(Graphics g, float x, float y, float w)
    {
        var card = new RectangleF(x, y, w, 150 * S);
        Box(g, card, th.Accent); Box(g, new RectangleF(card.X, card.Y, card.Width, 5 * S), th.Text);
        Txt(g, app.Watch.Running ? "RUNNING" : "ELAPSED", F(11, true), Ink, new RectangleF(card.X + 14 * S, card.Y + 14 * S, 300 * S, 16 * S), Fl);
        Txt(g, Watch.Text(app.Watch.Elapsed(DateTime.Now)), D(84), Ink, new RectangleF(card.X + 12 * S, card.Y + 34 * S, card.Width - 24 * S, 100 * S), Fl);
        y = card.Bottom + 14 * S;
        Btn(g, app.Watch.Running ? "Stop" : "Start", x, y, 100 * S, 36 * S, 2, () => { if (app.Watch.Running) app.Watch.Stop(DateTime.Now); else app.Watch.Start(DateTime.Now); app.Started(); Invalidate(); });
        Btn(g, "Lap", x + 110 * S, y, 100 * S, 36 * S, 0, () => { app.Watch.Lap(DateTime.Now); Invalidate(); });
        Btn(g, "Reset", x + 220 * S, y, 100 * S, 36 * S, 0, () => { app.Watch.Reset(); app.Started(); Invalidate(); });
        y += 56 * S;
        if (app.Watch.Laps.Count > 0)
        {
            y = Sec(g, "Laps", app.Watch.Laps.Count.ToString(), x, y, w);
            for (int i = app.Watch.Laps.Count - 1; i >= 0; i--)
            {
                float rh = 44 * S;
                Txt(g, (i + 1).ToString("00"), F(12), th.Sub, new RectangleF(x, y, 30 * S, rh), Fl);
                Txt(g, "Lap " + (i + 1), F(14, true), th.Text, new RectangleF(x + 34 * S, y + 4 * S, 200 * S, 20 * S), Fl);
                Txt(g, "+" + Watch.Text(app.Watch.Split(i)), F(12), th.Sub, new RectangleF(x + 34 * S, y + 24 * S, 200 * S, 18 * S), Fl);
                Txt(g, Watch.Text(app.Watch.Laps[i]), D(26), th.Text, new RectangleF(x, y, w, rh), Fr);
                Hline(g, x, x + w, y + rh, th.Line); y += rh;
            }
        }
        return y;
    }

    float PageFocus(Graphics g, float x, float y, float w, DateTime now)
    {
        var f = app.Focus;
        var card = new RectangleF(x, y, w, 170 * S);
        Box(g, card, th.Accent); Box(g, new RectangleF(card.X, card.Y, card.Width, 5 * S), th.Text);
        var total = Pomodoro.Length(f.Phase, c.FocusMin, c.ShortMin, c.LongMin);
        var left = f.Active ? f.Remaining(now) : total;
        string lab = f.Phase == 0 ? (f.Running ? "FOCUSING" : f.Active ? "FOCUS · PAUSED" : "FOCUS") : f.Name.ToUpperInvariant() + (f.Running || !f.Active ? "" : " · PAUSED");
        Txt(g, lab + " · " + (int)total.TotalMinutes + " MIN", F(11, true), Ink, new RectangleF(card.X + 14 * S, card.Y + 14 * S, card.Width, 16 * S), Fl);
        Txt(g, Dur.Span(left), D(84), Ink, new RectangleF(card.X + 12 * S, card.Y + 34 * S, card.Width - 24 * S, 100 * S), Fl);
        float frac = total.TotalSeconds <= 0 ? 0 : (float)Math.Max(0, Math.Min(1, 1 - left.TotalSeconds / total.TotalSeconds));
        Box(g, new RectangleF(card.X + 14 * S, card.Bottom - 20 * S, card.Width - 28 * S, 6 * S), Color.FromArgb(60, 0, 0, 0));
        Box(g, new RectangleF(card.X + 14 * S, card.Bottom - 20 * S, (card.Width - 28 * S) * frac, 6 * S), Ink);
        y = card.Bottom + 14 * S;
        Btn(g, f.Running ? "Pause" : f.Active ? "Resume" : "Start", x, y, 110 * S, 36 * S, 2, () => { if (f.Running) f.Pause(DateTime.Now); else f.Start(DateTime.Now, c.FocusMin, c.ShortMin, c.LongMin); app.Started(); Invalidate(); });
        Btn(g, "Skip", x + 120 * S, y, 100 * S, 36 * S, 0, () => { f.Advance(DateTime.Now, c.FocusMin, c.ShortMin, c.LongMin); app.Started(); Invalidate(); });
        Btn(g, "Reset", x + 230 * S, y, 100 * S, 36 * S, 0, () => { f.Reset(); app.Started(); Invalidate(); });
        y += 58 * S;
        y = Sec(g, "Lengths", "Changes apply from the next phase", x, y, w);
        y = Chips(g, "Focus", new[] { 15, 20, 25, 30, 45, 50 }, c.FocusMin, v => { c.FocusMin = v; }, x, y);
        y = Chips(g, "Short break", new[] { 3, 5, 10 }, c.ShortMin, v => { c.ShortMin = v; }, x, y);
        y = Chips(g, "Long break", new[] { 10, 15, 20, 30 }, c.LongMin, v => { c.LongMin = v; }, x, y);
        return y;
    }

    // A labelled row of chips (minutes or hours), the chosen one filled.
    float Chips(Graphics g, string label, int[] values, int current, Action<int> pick, float x, float y, Func<int, string> text = null)
    {
        Txt(g, label, F(14, true), th.Text, new RectangleF(x, y, 130 * S, 34 * S), Fl);
        for (int i = 0; i < values.Length; i++)
        {
            int v = values[i]; var r = new RectangleF(x + 140 * S + i * 62 * S, y, 56 * S, 34 * S);
            bool on = v == current;
            if (on) Box(g, r, th.Text); else Outline(g, r, th.Text);
            Txt(g, text != null ? text(v) : v.ToString(), F(13, true), on ? th.Bg : th.Text, r, Fc);
            Hit(r, () => { pick(v); c.Save(); Invalidate(); });
        }
        Hline(g, x, x + 1000 * S, y + 42 * S, th.Line); // clipped by the page
        return y + 46 * S;
    }

    float PageMeeting(Graphics g, float x, float y, float w)
    {
        var zones = TimeZoneInfo.GetSystemTimeZones();
        string idA = c.MeetA, idB = c.MeetB;
        if (idA == "" && idB == "") idB = c.List.Select(p => p.Zone).FirstOrDefault(z => z != "") ?? "";
        Func<string, TimeZoneInfo> tz = id => { try { return id == "" ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id); } catch { return TimeZoneInfo.Local; } };
        Func<string, string> nameOf = id => id == "" ? "This PC" : (c.List.FirstOrDefault(p => p.Zone == id) ?? new Place { Name = tz(id).StandardName }).Name;
        y = Sec(g, "Places and hours", null, x, y, w);
        Txt(g, "You", F(14, true), th.Text, new RectangleF(x, y, 130 * S, 36 * S), Fl);
        Btn(g, nameOf(idA) + "  ▾", x + 140 * S, y, 260 * S, 36 * S, 0, () => PickZone(true));
        y += 46 * S;
        Txt(g, "Them", F(14, true), th.Text, new RectangleF(x, y, 130 * S, 36 * S), Fl);
        Btn(g, nameOf(idB) + "  ▾", x + 140 * S, y, 260 * S, 36 * S, 0, () => PickZone(false));
        y += 46 * S;
        Func<int, string> hr = h => c.Use24h ? h + ":00" : (h % 12 == 0 ? 12 : h % 12) + (h < 12 ? "am" : "pm");
        y = Chips(g, "Work starts", new[] { 6, 7, 8, 9, 10 }, c.WorkStart, v => c.WorkStart = v, x, y, hr);
        y = Chips(g, "Work ends", new[] { 15, 16, 17, 18, 19, 20 }, c.WorkEnd, v => c.WorkEnd = v, x, y, hr);
        y = Sec(g, "Today", "Your hours on top, theirs below", x, y + 6 * S, w);
        TimeZoneInfo za = tz(idA), zb = tz(idB);
        var day = TimeZoneInfo.ConvertTime(DateTime.UtcNow, za).Date;
        var overlap = Meeting.Overlap(za, zb, day, c.WorkStart, c.WorkEnd);
        float cw = w / 24f, ch = 34 * S;
        for (int row = 0; row < 2; row++)
        {
            var z = row == 0 ? za : zb; float ry = y + row * (ch + 4 * S);
            for (int h = 0; h < 24; h++)
            {
                var local = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(day.AddHours(h), DateTimeKind.Unspecified), za, z);
                int lh = local.Hour; bool work = lh >= c.WorkStart && lh < c.WorkEnd, both = overlap.Contains(h);
                var r = new RectangleF(x + h * cw, ry, cw, ch);
                Box(g, r, both ? th.Accent : work ? Draw.Mix(th.Bg, th.Text, 0.22f) : Draw.Mix(th.Bg, th.Text, 0.06f));
                Txt(g, lh.ToString(), F(10, true), both ? Ink : work ? th.Text : th.Sub, r, Fc);
                Outline(g, r, th.Bg, 1);
            }
        }
        y += 2 * ch + 12 * S;
        var theirs = overlap.Select(h => TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(day.AddHours(h), DateTimeKind.Unspecified), za, zb).Hour).OrderBy(h => h).ToList();
        Txt(g, overlap.Count == 0 ? "No shared working hours with these settings. Wider working hours may help."
            : "Both at work: " + string.Join(", ", Meeting.Ranges(overlap, c.Use24h)) + " for you, which is " + string.Join(", ", Meeting.Ranges(theirs, c.Use24h)) + " for them.",
            F(13), th.Text, new RectangleF(x, y, w, 50 * S), new StringFormat());
        return y + 60 * S;
    }

    // ---- actions
    void Edit(int idx, Action<Alarm> f, bool remove = false)
    {
        var l = Alarms.Parse(c.Alarms);
        if (idx < l.Count) { if (remove) l.RemoveAt(idx); else f(l[idx]); }
        c.Alarms = Alarms.Join(l); c.Save(); Invalidate();
    }

    void EditTime(int idx)
    {
        var l = Alarms.Parse(c.Alarms); if (idx >= l.Count) return;
        var t = ClockForm.Prompt("Alarm time", "Time (for example 7:30 or 6:45pm):", new DateTime(2000, 1, 1, l[idx].Hour, l[idx].Minute, 0).ToString("HH:mm"));
        if (t == null) return;
        var span = Alarms.ParseTime(t);
        if (span == null) { MessageBox.Show(this, "That isn't a time. Try 7:30 or 6:45pm.", "Kinetik Clock"); return; }
        Edit(idx, a => { a.Hour = span.Value.Hours; a.Minute = span.Value.Minutes; });
        var s = Alarms.Parse(c.Alarms); c.Alarms = Alarms.Join(s.OrderBy(x => x.Hour * 60 + x.Minute)); c.Save();
    }

    void RenameAlarm(int idx)
    {
        var l = Alarms.Parse(c.Alarms); if (idx >= l.Count) return;
        var t = ClockForm.Prompt("Alarm label", "Label:", l[idx].Label);
        if (t != null) Edit(idx, a => a.Label = t.Trim());
    }

    void NewAlarm()
    {
        var t = ClockForm.Prompt("New alarm", "Time (for example 7:30 or 6:45pm):", "7:00");
        if (t == null) return;
        var span = Alarms.ParseTime(t);
        if (span == null) { MessageBox.Show(this, "That isn't a time. Try 7:30 or 6:45pm.", "Kinetik Clock"); return; }
        var label = ClockForm.Prompt("New alarm", "Label (optional):", "") ?? "";
        var l = Alarms.Parse(c.Alarms);
        l.Add(new Alarm { Hour = span.Value.Hours, Minute = span.Value.Minutes, Label = label.Trim() });
        c.Alarms = Alarms.Join(l.OrderBy(x => x.Hour * 60 + x.Minute)); c.Save(); Invalidate();
    }

    void StartTimer(TimeSpan len) { app.Timers.Add(new RunningTimer { End = DateTime.Now + len, Name = Dur.Span(len) + " timer" }); app.Started(); Invalidate(); }

    void CustomTimer()
    {
        var t = ClockForm.Prompt("Timer", "How long? (for example 90s, 12m, 1h30m or 12:30)", "10m");
        if (t == null) return;
        var len = Dur.ParseDuration(t);
        if (len == null || len.Value.TotalSeconds < 1 || len.Value.TotalHours > 24) { MessageBox.Show(this, "That isn't a length of time. Try 90s, 12m or 1h30m.", "Kinetik Clock"); return; }
        StartTimer(len.Value);
    }

    // The place menu: this PC, the clock's own places, then any other time zone.
    void PickZone(bool you)
    {
        var m = new ContextMenuStrip();
        Action<string> set = id => { if (you) c.MeetA = id; else c.MeetB = id; c.Save(); Invalidate(); };
        m.Items.Add("This PC", null, (s, e) => set(""));
        foreach (var p in c.List) if (p.Zone != "") { var z = p.Zone; m.Items.Add(p.Name, null, (s, e) => set(z)); }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Another time zone…", null, (s, e) =>
        {
            using (var f = new Form { Text = "Time zone", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(420, 90), Font = new Font("Segoe UI", 9.5f) })
            {
                var zs = TimeZoneInfo.GetSystemTimeZones().ToList();
                var cb = new ComboBox { Left = 12, Top = 14, Width = 396, DropDownStyle = ComboBoxStyle.DropDownList };
                cb.Items.AddRange(zs.Select(z => (object)z.DisplayName).ToArray()); cb.SelectedIndex = 0;
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 252, Top = 52, Width = 75 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 333, Top = 52, Width = 75 };
                f.Controls.AddRange(new Control[] { cb, ok, cancel }); f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) == DialogResult.OK) set(zs[cb.SelectedIndex].Id);
            }
        });
        m.Show(Cursor.Position);
    }

    // ---- input
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        for (int i = hits.Count - 1; i >= 0; i--)
            // a page row scrolled out of sight must not be clickable
            if (hits[i].Item1.Contains(e.Location) && (!hits[i].Item3 || contentR.Contains(e.Location))) { hits[i].Item2(); return; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool over = false;
        foreach (var h in hits) if (h.Item1.Contains(e.Location) && (!h.Item3 || contentR.Contains(e.Location))) { over = true; break; }
        Cursor = over ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        scroll = Math.Max(0, Math.Min(maxScroll, scroll - e.Delta / 120f * 48 * S)); Invalidate();
    }
}

// A grid of theme tiles, the same picker as Kinetik Calendar and Kinetik's widget settings.
class ThemePicker : Form
{
    public static Color Page { get { return KinetikSuite.Look.Current.Bg; } }
    public static Color Card { get { return KinetikSuite.Look.Current.Card; } }
    public static Color CardHi { get { return KinetikSuite.Look.Current.Hover; } }
    public static Color Accent { get { return KinetikSuite.Look.Current.Accent; } }
    public static Color TextCol { get { return KinetikSuite.Look.Current.Text; } }
    public static Color SubCol { get { return KinetikSuite.Look.Current.Sub; } }

    public ThemePicker(string current, Action<string> chosen)
    {

        HandleCreated += (s, e) => KinetikSuite.Look.Current.Window(Handle); // title bar in the Kinetik apps' theme
        Text = "Kinetik Clock theme";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; TopMost = true; ShowInTaskbar = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BackColor = Page;
        float k = DeviceDpi / 96f;
        var flow = new FlowLayoutPanel { Left = (int)(16 * k), Top = (int)(16 * k), Width = (int)(3 * 118 * k), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MaximumSize = new Size((int)(3 * 118 * k), 0), WrapContents = true, BackColor = Page };
        foreach (var name in new[] { "Auto", "App" }.Concat(Theme.All.Select(t => t.Name)))
        {
            var tile = new ThemeTile(name, string.Equals(name, current, StringComparison.OrdinalIgnoreCase), k);
            tile.Click += (s, e) =>
            {
                foreach (ThemeTile o in flow.Controls) o.SetSelected(o == tile);
                chosen(tile.ThemeName);
            };
            flow.Controls.Add(tile);
        }
        Controls.Add(flow);
        ClientSize = new Size(flow.Right + (int)(8 * k), flow.Bottom + (int)(8 * k));
    }
}

class ThemeTile : Control
{
    public readonly string ThemeName;
    bool selected, hot;
    float sel;
    readonly float k;
    readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 15 };
    static readonly Color[] Bars = { Color.FromArgb(77, 166, 255), Color.FromArgb(56, 198, 180), Color.FromArgb(240, 88, 88) };

    public ThemeTile(string name, bool isSelected, float scale)
    {
        ThemeName = name; selected = isSelected; sel = isSelected ? 1 : 0; k = scale;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Size = new Size(I(110), I(84));
        Margin = new Padding(0, 0, I(8), I(8));
        Cursor = Cursors.Hand;
        BackColor = ThemePicker.Page;
        t.Tick += (s, e) =>
        {
            float target = selected ? 1 : 0;
            sel += (target - sel) * 0.3f;
            if (Math.Abs(target - sel) < 0.02f) { sel = target; t.Stop(); }
            Invalidate();
        };
    }

    int I(float v) { return (int)Math.Round(v * k); }
    public void SetSelected(bool v) { if (selected == v) return; selected = v; t.Start(); }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void Dispose(bool disposing) { if (disposing) t.Dispose(); base.Dispose(disposing); }

    static void Fill(Graphics g, RectangleF r, float rad, Color c) { using (var p = Draw.Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var outer = new RectangleF(1, 1, Width - 3, Height - 3);
        Fill(g, outer, I(10), hot ? ThemePicker.CardHi : ThemePicker.Card);
        if (sel > 0) using (var p = Draw.Round(outer, I(10))) using (var pen = new Pen(Color.FromArgb((int)(255 * sel), ThemePicker.Accent), 2)) g.DrawPath(pen, p);
        var inner = new RectangleF(I(8), I(8), Width - I(16), Height - I(34));
        if (ThemeName == "Auto")
        {
            Mini(g, inner, Theme.Get("Signal Dark"));
            var st = g.Save();
            g.SetClip(new RectangleF(inner.X + inner.Width / 2, inner.Y, inner.Width, inner.Height));
            Mini(g, inner, Theme.Get("Signal Light"));
            g.Restore(st);
        }
        else Mini(g, inner, Theme.Get(ThemeName));
        using (var f = new Font(Draw.Family, 9f))
            TextRenderer.DrawText(g, ThemeName == "Auto" ? "Match Windows" : ThemeName == "App" ? "Match app theme" : ThemeName, f, new Rectangle(0, Height - I(26), Width, I(20)), selected ? ThemePicker.TextCol : ThemePicker.SubCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    void Mini(Graphics g, RectangleF r, Theme th)
    {
        Fill(g, r, I(6), th.Bg);
        float x = r.X + I(7), w = r.Width - I(14), y = r.Y + I(7);
        using (var b = new SolidBrush(th.Accent)) g.FillEllipse(b, x, y, I(7), I(7));
        Fill(g, new RectangleF(x + I(11), y + I(1), w * 0.45f, I(4)), I(2), th.Text);
        for (int i = 0; i < 3; i++)
        {
            float yy = y + I(13) + i * I(9);
            Fill(g, new RectangleF(x, yy, I(3), I(6)), 1.5f * k, Bars[i]);
            Fill(g, new RectangleF(x + I(7), yy + I(1), w * (0.62f - i * 0.12f), I(4)), I(2), Color.FromArgb(150, th.Sub));
            Fill(g, new RectangleF(x + w - I(14), yy + I(1), I(14), I(4)), I(2), Color.FromArgb(200, th.Text));
        }
    }
}

// Pick a time zone (searchable by city or zone name) and give it a label.
class PlaceDialog : Form
{
    public Place Result;
    readonly TextBox search, name;
    readonly ListBox list;
    readonly List<TimeZoneInfo> zones = TimeZoneInfo.GetSystemTimeZones().ToList();

    public PlaceDialog()
    {

        HandleCreated += (s, e) => KinetikSuite.Look.Current.Window(Handle); // title bar in the Kinetik apps' theme
        Text = "Add a place";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; TopMost = true;
        ClientSize = new Size(460, 440);
        BackColor = KinetikSuite.Look.Current.Card; ForeColor = KinetikSuite.Look.Current.Text;
        Font = new Font("Segoe UI", 9.5f);
        Color field = KinetikSuite.Look.Current.Hover;

        Controls.Add(new Label { Text = "Search for a city or time zone:", Left = 12, Top = 12, AutoSize = true });
        search = new TextBox { Left = 12, Top = 34, Width = 436, BackColor = field, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle };
        list = new ListBox { Left = 12, Top = 64, Width = 436, Height = 270, BackColor = field, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false };
        Controls.Add(new Label { Text = "Name shown on the clock:", Left = 12, Top = 344, AutoSize = true });
        name = new TextBox { Left = 12, Top = 366, Width = 436, BackColor = field, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle };
        var ok = new Button { Text = "Add", Left = 292, Top = 402, Width = 75, FlatStyle = FlatStyle.Flat };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 373, Top = 402, Width = 75, FlatStyle = FlatStyle.Flat };
        Controls.AddRange(new Control[] { search, list, name, ok, cancel });
        AcceptButton = ok; CancelButton = cancel;

        search.TextChanged += (s, e) => Fill();
        search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Down && list.Items.Count > 0) { list.Focus(); list.SelectedIndex = 0; e.Handled = true; } };
        list.SelectedIndexChanged += (s, e) =>
        {
            var z = list.SelectedItem as Zone;
            if (z != null) name.Text = GuessName(z.Tz, search.Text);
        };
        list.DoubleClick += (s, e) => ok.PerformClick();
        ok.Click += (s, e) =>
        {
            var z = list.SelectedItem as Zone;
            if (z == null) { search.Focus(); return; }
            Result = new Place { Name = string.IsNullOrWhiteSpace(name.Text) ? GuessName(z.Tz, "") : name.Text.Trim(), Zone = z.Tz.Id };
            DialogResult = DialogResult.OK;
        };
        Fill();
    }

    class Zone
    {
        public TimeZoneInfo Tz;
        public override string ToString()
        {
            var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Tz);
            return Tz.DisplayName + "   —   " + now.ToString("t");
        }
    }

    void Fill()
    {
        string q = search.Text.Trim().ToLowerInvariant();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var z in zones)
            if (q == "" || z.DisplayName.ToLowerInvariant().Contains(q) || z.Id.ToLowerInvariant().Contains(q) || z.StandardName.ToLowerInvariant().Contains(q))
                list.Items.Add(new Zone { Tz = z });
        list.EndUpdate();
        if (list.Items.Count == 1) list.SelectedIndex = 0;
    }

    // "(UTC+09:00) Osaka, Sapporo, Tokyo" → the city that was searched for, or else the last one listed.
    static string GuessName(TimeZoneInfo tz, string query)
    {
        string dn = tz.DisplayName;
        int i = dn.IndexOf(')');
        var cities = (i >= 0 ? dn.Substring(i + 1) : dn).Split(',').Select(s => s.Trim()).Where(s => s != "").ToList();
        if (cities.Count == 0) return tz.Id;
        var hit = cities.FirstOrDefault(s => query.Trim() != "" && s.ToLowerInvariant().Contains(query.Trim().ToLowerInvariant()));
        return hit ?? cities.Last();
    }
}

// ======================================================================= Settings backup
// Copies the app's settings (HKCU\Software\<KeyName>) to "<KeyName>-settings.reg" next to the exe, so they survive a
// Windows reinstall when the app folder is kept (on OneDrive, a USB stick…). It's a normal .reg export, so
// double-clicking the file restores the settings as well. A restore runs after the app has closed, so nothing the app
// saves on the way out can overwrite it, and then the app starts again with the restored settings.
// Same code in every Kinetik app.
static class Backup
{
    public static string KeyName, AppTitle;
    public static Action BeforeExit; // e.g. hide the tray icon, as the app's own Exit does
    static bool restoreAfterExit;

    public static string FilePath
    {
        get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), KeyName + "-settings.reg"); }
    }
    public static bool Exists { get { return System.IO.File.Exists(FilePath); } }
    public static string SavedText
    {
        get { return Exists ? System.IO.File.GetLastWriteTime(FilePath).ToString("d MMM yyyy, h:mm tt") : "never"; }
    }

    static bool HasSettings
    {
        get
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\" + KeyName)) return k != null; }
            catch { return true; }
        }
    }

    static bool Reg(string args) { return KinetikSuite.RegistryFiles.Run(args); }

    static bool FileIsOurs()
    {
        try
        {
            string own = "[HKEY_CURRENT_USER\\Software\\" + KeyName;
            bool any = false;
            foreach (var line in System.IO.File.ReadAllLines(FilePath))
            {
                var l = line.Trim();
                if (!l.StartsWith("[")) continue;
                if (!l.StartsWith(own + "]", StringComparison.OrdinalIgnoreCase) && !l.StartsWith(own + "\\", StringComparison.OrdinalIgnoreCase)) return false;
                any = true;
            }
            return any;
        }
        catch { return false; }
    }

    static bool Import()
    {
        try { return FileIsOurs() && KinetikSuite.RegistryFiles.Replace(FilePath, new[] { KeyName }); }
        catch (Exception ex) { Say(ex.Message, MessageBoxIcon.Warning); return false; }
    }

    static void Say(string text, MessageBoxIcon icon) { MessageBox.Show(text, AppTitle, MessageBoxButtons.OK, icon); }

    // At launch: no settings in the registry (a fresh Windows) but a backup beside the exe, so offer it.
    public static void OfferRestore()
    {
        if (HasSettings || !Exists) return;
        if (MessageBox.Show("There are saved " + AppTitle + " settings in this folder, from " + SavedText + ".\n\nRestore them?",
                AppTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (!Import()) Say("Couldn't restore the settings from\n" + FilePath, MessageBoxIcon.Warning);
    }

    public static void SaveNow()
    {
        if (Reg("export \"HKCU\\Software\\" + KeyName + "\" \"" + FilePath + "\" /y"))
            Say("Settings backed up to\n" + FilePath + "\n\nKeep this file with the app. After reinstalling Windows, " + AppTitle + " offers to restore it the first time it starts.", MessageBoxIcon.Information);
        else
            Say("Couldn't save the backup to\n" + FilePath + "\n\nCheck that the folder isn't read-only.", MessageBoxIcon.Warning);
    }

    public static void RestoreNow()
    {
        if (!Exists) { Say("There's no backup yet. Use \"Back up settings\" first.\n\nIt would be saved as\n" + FilePath, MessageBoxIcon.Information); return; }
        if (!FileIsOurs()) { Say("The backup file isn't a " + AppTitle + " settings file, so it wasn't used.", MessageBoxIcon.Warning); return; }
        if (MessageBox.Show("Replace the current settings with the backup from " + SavedText + "?\n\n" + AppTitle + " will restart.",
                AppTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        restoreAfterExit = true;
        if (BeforeExit != null) try { BeforeExit(); } catch { }
        Application.Exit();
    }

    // Called from Main once the app has closed and released its single-instance lock.
    public static void AfterExit()
    {
        if (!restoreAfterExit) return;
        if (!Import()) Say("Couldn't restore the settings from\n" + FilePath, MessageBoxIcon.Warning);
        try { System.Diagnostics.Process.Start(Application.ExecutablePath); } catch { }
    }
}

// ======================================================================= The right-click menu every Kinetik widget shares
// The look, placement, startup and backup options, in the same order and the same words in every Kinetik app, so they
// feel like one set. Each app adds its own items above. Same code in every Kinetik app.
#pragma warning disable 0649 // the hooks an app has no use for stay null
class CommonMenu
{
    public static readonly int[] Scales = { 80, 90, 100, 115, 125, 150 };
    public static readonly int[] Opacities = { 100, 95, 80, 65, 50, 30, 0 };
    public const int DefaultOpacity = 95;
    public static readonly string[] Fonts = { "Segoe UI Variable Text", "Segoe UI", "Bahnschrift", "Calibri", "Aptos", "Inter", "Cascadia Code", "Consolas", "Verdana", "Georgia" };

    // Settings saved before the shared default changed from 92% to 95% move with it; any other choice is kept.
    public static int Migrate(int opacity) { return opacity == 92 ? DefaultOpacity : opacity; }

    public string Title, Version;
    public Action OpenTheme;                                        // opens the theme picker (or the page with it)
    public Action LookChanged;                                      // optional: after the App theme changes
    public Func<int> Scale; public Action<int> SetScale;
    public int[] Widths; public Func<int> CardWidth; public Action<int> SetCardWidth; // optional: Narrow, Normal, Wide
    public Func<string> FontName; public Action<string> SetFontName;   // optional; "" = the default font
    public Func<int> Opacity; public Action<int> SetOpacity;
    public Func<int> Layer; public Action<int> SetLayer;
    public Func<bool> Locked; public Action<bool> SetLocked;
    public Func<bool> ClickThrough; public Action<bool> SetClickThrough; // optional
    public Func<bool> Snap; public Action<bool> SetSnap;
    public string LockText = "Lock position";
    public Action OpenSettings;                                     // optional: the app's Settings window
    public Func<bool> RunAtStartup; public Action<bool> SetRunAtStartup;   // optional
    public Action BackUp, Restore; public Func<string> LastBackup; // optional
    public Action Exit;                                         // optional

    static ToolStripMenuItem Item(string text, bool check, Action click)
    {
        var it = new ToolStripMenuItem(text) { Checked = check };
        it.Click += (s, e) => click();
        return it;
    }

    static bool HasFont(string name)
    {
        try { using (var f = new FontFamily(name)) return f.Name == name; } catch { return false; }
    }

    // Appearance and placement: Theme, Size, Font, Background opacity, Placement.
    public void AddLook(ToolStripItemCollection items)
    {
        if (OpenTheme != null) items.Add(Item("Widget theme…", false, OpenTheme));
        items.Add(KinetikSuite.Look.MenuItem(LookChanged)); // the theme of every Kinetik app's windows and menus

        var size = new ToolStripMenuItem("Size");
        foreach (var s in Scales) { int v = s; size.DropDownItems.Add(Item(v + "%", Scale() == v, () => SetScale(v))); }
        if (Widths != null)
        {
            size.DropDownItems.Add(new ToolStripSeparator());
            string[] names = { "Narrow", "Normal", "Wide" };
            for (int i = 0; i < Widths.Length && i < 3; i++) { int v = Widths[i]; size.DropDownItems.Add(Item(names[i], CardWidth() == v, () => SetCardWidth(v))); }
        }
        items.Add(size);

        if (FontName != null)
        {
            var font = new ToolStripMenuItem("Font");
            font.DropDownItems.Add(Item("Default", FontName() == "", () => SetFontName("")));
            foreach (var n in Fonts.Where(HasFont)) { string v = n; font.DropDownItems.Add(Item(v, FontName() == v, () => SetFontName(v))); }
            if (FontName() != "" && !Fonts.Contains(FontName())) font.DropDownItems.Add(Item(FontName(), true, () => { }));
            items.Add(font);
        }

        var opacity = new ToolStripMenuItem("Background opacity");
        foreach (var o in Opacities) { int v = o; opacity.DropDownItems.Add(Item(v + "%", Opacity() == v, () => SetOpacity(v))); }
        if (!Opacities.Contains(Opacity())) opacity.DropDownItems.Add(Item(Opacity() + "%", true, () => { }));
        items.Add(opacity);

        var place = new ToolStripMenuItem("Placement");
        string[] layers = { "On the desktop", "Normal window", "Always on top" };
        for (int i = 0; i < 3; i++) { int v = i; place.DropDownItems.Add(Item(layers[i], Layer() == v, () => SetLayer(v))); }
        place.DropDownItems.Add(new ToolStripSeparator());
        place.DropDownItems.Add(Item(LockText, Locked(), () => SetLocked(!Locked())));
        if (ClickThrough != null) place.DropDownItems.Add(Item("Click-through when locked", ClickThrough(), () => SetClickThrough(!ClickThrough())));
        place.DropDownItems.Add(Item("Snap to screen edges", Snap(), () => SetSnap(!Snap())));
        items.Add(place);
    }

    // The rest: Settings…, Run at startup, Backup, then the version and Exit.
    public void AddEnd(ToolStripItemCollection items)
    {
        items.Add(new ToolStripSeparator());
        if (OpenSettings != null) items.Add(Item("Settings…", false, OpenSettings));
        if (RunAtStartup != null) items.Add(Item("Run at startup", RunAtStartup(), () => SetRunAtStartup(!RunAtStartup())));
        if (BackUp != null)
        {
            var backup = new ToolStripMenuItem("Backup");
            backup.DropDownItems.Add(Item("Back up settings", false, BackUp));
            backup.DropDownItems.Add(Item("Restore settings…", false, Restore));
            backup.DropDownItems.Add(new ToolStripMenuItem("Last backup: " + LastBackup()) { Enabled = false });
            items.Add(backup);
        }
        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem(Title + " " + Version) { Enabled = false });
        if (Exit != null) items.Add(Item("Exit", false, Exit));
    }

    // The same options as the shared pages of a settings window (Look, Placement, General, About).
    public KinetikSuite.SettingsWindow.Common ForSettings()
    {
        return new KinetikSuite.SettingsWindow.Common
        {
            Title = Title, Version = Version, OpenTheme = OpenTheme,
            Scale = Scale, SetScale = SetScale, Scales = Scales, Widths = Widths, CardWidth = CardWidth, SetCardWidth = SetCardWidth,
            FontName = FontName, SetFontName = SetFontName, Fonts = Fonts.Where(HasFont).ToArray(),
            Opacity = Opacity, SetOpacity = SetOpacity, Opacities = Opacities,
            Layer = Layer, SetLayer = SetLayer, Locked = Locked, SetLocked = SetLocked, LockText = LockText,
            ClickThrough = ClickThrough, SetClickThrough = SetClickThrough, Snap = Snap, SetSnap = SetSnap,
            RunAtStartup = RunAtStartup, SetRunAtStartup = SetRunAtStartup, BackUp = BackUp, Restore = Restore, LastBackup = LastBackup,
        };
    }

    public void AddAll(ToolStripItemCollection items) { AddLook(items); AddEnd(items); }
}
#pragma warning restore 0649
