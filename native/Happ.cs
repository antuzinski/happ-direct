using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Happ {
    static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"FlyFrogLLC\Happ\Happ.exe");
    static readonly int CurrentSession = Process.GetCurrentProcess().SessionId;

    public static Process Find() {
        var apps = Process.GetProcessesByName("Happ").Where(p => p.SessionId == CurrentSession).ToArray();
        if (apps.Length == 0) return null;
        if (apps.Length != 1 || !String.Equals(apps[0].MainModule.FileName, Exe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Проверьте, что запущен один экземпляр Happ из Program Files.");
        return apps[0];
    }

    // Only count Xray instances managed by Happ, not other VPN clients.
    public static bool Connected() {
        var parents = Process.GetProcessesByName("happd").Concat(Process.GetProcessesByName("Happ")).Select(p => p.Id).ToArray();
        if (Process.GetProcessesByName("xray").Length == 0) return false;
        using (var query = new ManagementObjectSearcher("SELECT ParentProcessId FROM Win32_Process WHERE Name='xray.exe'"))
        using (var rows = query.Get()) {
            foreach (ManagementObject row in rows)
                if (parents.Contains(Convert.ToInt32(row["ParentProcessId"]))) return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential, Pack=4)]
    struct AppId { public int pid; public long created; }
    [DllImport("rstrtmgr.dll", CharSet=CharSet.Unicode)]
    static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")]
    static extern int RmRegisterResources(uint session, int files, IntPtr names, int count, ref AppId app, int services, IntPtr serviceNames);
    [DllImport("rstrtmgr.dll")]
    static extern int RmShutdown(uint session, int flags, IntPtr callback);
    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint session);

    public static void Close(Process app) {
        uint session;
        var id = new AppId {pid=app.Id, created=app.StartTime.ToFileTimeUtc()};
        if (RmStartSession(out session, 0, new StringBuilder(33)) != 0)
            throw new InvalidDataException("Windows не смогла начать перезапуск Happ.");
        try {
            if (RmRegisterResources(session, 0, IntPtr.Zero, 1, ref id, 0, IntPtr.Zero) != 0)
                throw new InvalidDataException("Не удалось выбрать процесс Happ для перезапуска.");
            int code = RmShutdown(session, 0, IntPtr.Zero);
            if (!app.WaitForExit(4000))
                throw new InvalidDataException("Happ не закрылся. Код Windows " + code + ". Сохраните изменения и закройте Happ через трей.");
        } finally { RmEndSession(session); }
    }

    static void Launch(string arg) {
        // Start via Explorer so the application outlives Chrome's native host.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        shell.ShellExecute(Exe, arg, Path.GetDirectoryName(Exe), "open", 0);
    }

    public static void Restore(bool reconnect) {
        if (Find() == null) Launch(reconnect ? "happ://connect" : "--autostart");
        for (int i=0; i<40 && Find()==null; i++) Thread.Sleep(150);
        Thread.Sleep(1800);
        if (Find()==null) throw new IOException("Happ");
        if (!reconnect) return;

        for (int i=0; i<100; i++) {
            Thread.Sleep(250);
            if ((i==12 || i==44) && !Connected()) Launch("happ://connect");
            if (Connected()) {
                Thread.Sleep(900);
                if (Connected()) return;
            }
        }
        throw new IOException("Xray");
    }
}
