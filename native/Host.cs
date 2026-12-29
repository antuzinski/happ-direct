using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

static class Host {
    const string Origin = "chrome-extension://nddcahopgalmgomplbdlommpjfolhfno/";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer {MaxJsonLength = 8388608};
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
#if TEST
    static readonly string FileName = Path.Combine(Home, "routing.json");
#else
    static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Happ\routing.json");
#endif

    static string Validate(string hostname) {
        if (hostname == null || hostname.Length > 253 ||
            !Regex.IsMatch(hostname, @"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\z") ||
            Regex.IsMatch(hostname, @"\.[0-9]+$"))
            throw new InvalidDataException("Откройте сайт с доменным именем. IP-адреса и локальные имена не поддерживаются.");
        return hostname;
    }

    static bool Covers(string rule, string site) {
        string entry = rule.Trim().ToLowerInvariant();
        if (entry.StartsWith("full:")) return entry == "full:" + site;
        if (entry.StartsWith("domain:")) entry = entry.Substring(7);
        return entry == site || (entry.Length > 0 && site.EndsWith("." + entry, StringComparison.Ordinal));
    }

    static string Plan(string source, Map target, string site) {
        var config = (Map)Json.DeserializeObject(source);
        if (!Equals(config["version"], 2)) throw new InvalidDataException("Версия файла правил Happ не поддерживается.");
        var selected = ((object[])config["subConfigs"]).Cast<Map>().Where(s =>
            Equals(s["subscriptionId"], target["subscriptionId"]) && Equals(s["enabled"], true) &&
            Equals(s["selectedProfile"], target["name"])).ToArray();
        var profiles = ((object[])config["routings"]).Cast<Map>().ToArray();
        var matches = profiles.Where(p => Equals(p["subscriptionId"], target["subscriptionId"]) &&
            Equals(p["name"], target["name"])).ToArray();
        if (selected.Length != 1 || matches.Length != 1)
            throw new InvalidDataException("Нужный профиль Direct выключен или переименован. Проверьте выбор профиля в Happ.");
        var profile = matches[0];
        var sites = ((object[])profile["directSites"]).Cast<string>().ToArray();
        if (sites.Any(rule => Covers(rule, site))) return null;
        foreach (string key in new []{"blockSites", "proxySites"})
            if (((object[])profile[key]).Cast<string>().Any(rule => Covers(rule, site)))
                throw new InvalidDataException("Домен уже указан в Proxy или Block. Проверьте правила Happ.");

        // Preserve the exact bytes of other settings, including the provider snapshot.
        var fields = Regex.Matches(source, @"""directSites""\s*:\s*\[");
        if (fields.Count != profiles.Length) throw new InvalidDataException("Неизвестный формат списка Direct.");
        var field = fields[Array.IndexOf(profiles, profile)];
        string ruleText = "domain:" + site;
        string changed = source.Insert(field.Index + field.Length,
            "\n                " + Json.Serialize(ruleText) + (sites.Length > 0 ? "," : ""));
        profile["directSites"] = new[]{ruleText}.Concat(sites).ToArray();
        if (Json.Serialize(config) != Json.Serialize((Map)Json.DeserializeObject(changed)))
            throw new InvalidDataException("Не удалось проверить изменённый список Direct.");
        return changed;
    }

    static void Write(string before, string after) {
        string temp = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temp, after, Utf8);
            if (File.ReadAllText(temp, Utf8) != after || File.ReadAllText(FileName, Utf8) != before)
                throw new InvalidDataException("Happ изменил настройки. Повторите нажатие.");
            File.Replace(temp, FileName, FileName + ".happ-direct.bak");
            if (File.ReadAllText(FileName, Utf8) != after) throw new IOException();
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static object Add(string site) {
        var target = Json.Deserialize<Map>(File.ReadAllText(Path.Combine(Home,"target.json"), Utf8));
        string name = (string)target["name"];
        if (Plan(File.ReadAllText(FileName, Utf8), target, site) == null)
            return new {status="exists", profile=name};
#if TEST && !LIVE_RESTART
        System.Diagnostics.Process app = null;
#else
        var app = Happ.Find();
#endif
        bool reconnect = app != null && Happ.Connected();
        bool saved = false;
        string warning = null;
        try {
            if (app != null) Happ.Close(app);
            string before = File.ReadAllText(FileName, Utf8);
            string after = Plan(before, target, site);
            if (after != null) Write(before, after);
            saved = true;
        } finally {
            if (app != null && app.HasExited) {
                try { Happ.Restore(reconnect); }
                catch {
                    if (!saved) throw new InvalidDataException("Сбой записи. Проверьте Happ и подключение VPN.");
                    warning = "Правило сохранено. Проверьте запуск Happ и подключение VPN.";
                }
            }
        }
        if (Plan(File.ReadAllText(FileName, Utf8), target, site) != null)
            throw new InvalidDataException("Happ перезаписал правило. Проверьте профиль Direct.");
        return new {status="added", profile=name, restarted=app!=null, warning=warning};
    }

    static object Handle() {
        var input = new BinaryReader(Console.OpenStandardInput());
        int size = input.ReadInt32();
        if (size < 1 || size > 1024) throw new InvalidDataException("Неверная длина запроса.");
        var bytes = input.ReadBytes(size);
        if (bytes.Length != size) throw new EndOfStreamException();
        var request = Json.Deserialize<Map>(Utf8.GetString(bytes));
        var site = Validate((string)request["hostname"]);
        using (var mutex = new Mutex(false, @"Local\HappDirectWrite")) {
            try {
                if (!mutex.WaitOne(0)) throw new InvalidDataException("Дождитесь перезапуска Happ и нажмите ещё раз.");
            } catch (AbandonedMutexException) {}
            try { return Add(site); } finally { mutex.ReleaseMutex(); }
        }
    }

    [STAThread]
    static void Main(string[] args) {
        if (args.Length == 0 || args[0] != Origin) return;
        object reply;
        try { reply = Handle(); }
        catch (InvalidDataException e) { reply = new {error=e.Message}; }
        catch (Exception e) { reply = new {error="Проверьте настройки Happ и VPN. Ошибка " + e.GetType().Name}; }
        byte[] bytes = Utf8.GetBytes(Json.Serialize(reply));
        using (var output = new BinaryWriter(Console.OpenStandardOutput())) {
            output.Write(bytes.Length);
            output.Write(bytes);
        }
    }
}
