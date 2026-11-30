// HSH Gamepad | Telegram: @HSHGamepad
using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace GamepadServer;

/// <summary>
/// اجرا همراه ویندوز، بدون پنجره (فقط آیکون tray).
/// برنامه با دسترسی ادمین اجرا میشه (app.manifest) و ویندوز برنامه‌ی نیازمند ادمین رو از کلید Run / پوشه‌ی Startup بلاک میکنه؛
/// برای همین از Task Scheduler با «Run with highest privileges» روی لاگین استفاده میکنیم (بدون پنجره‌ی UAC).
/// </summary>
public static class StartupTask
{
    /// <summary>آرگومانی که Task به برنامه میده: پنجره نشون نده، فقط tray</summary>
    public const string Arg = "--startup";

    private const string TaskName = "HSH Gamepad Startup";

    /// <summary>روشن = ساختن/به‌روز کردن Task (اگه برنامه جابه‌جا شده باشه مسیر جدید ثبت میشه)؛ خاموش = حذفش. بی‌سروصدا و بدون خطا.</summary>
    public static void Apply(bool on)
    {
        try { if (on) Create(); else Delete(); }
        catch { }
    }

    private static int RunSchtasks(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi);
        if (p == null) return -1;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return -1; }
        return p.ExitCode;
    }

    private static void Create()
    {
        string exe = Path.GetFullPath(Application.ExecutablePath);
        string user = WindowsIdentity.GetCurrent().Name;
        string xml =
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo><Description>HSH Gamepad: start hidden in the tray when you sign in</Description></RegistrationInfo>\r\n" +
            "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + SecurityElement.Escape(user) + "</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>\r\n" +
            "  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
            "  <Settings>\r\n" +
            "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
            "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
            "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
            "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
            "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
            "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
            "    <Enabled>true</Enabled>\r\n" +
            "  </Settings>\r\n" +
            "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>" + Arg + "</Arguments><WorkingDirectory>" +
            SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "") + "</WorkingDirectory></Exec></Actions>\r\n" +
            "</Task>\r\n";
        string tmp = Path.Combine(Path.GetTempPath(), "hsh-startup-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);      // schtasks /XML: UTF-16
            RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F");
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    private static void Delete() => RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
}
