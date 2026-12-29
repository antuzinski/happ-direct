"""Run with Python 3 and Playwright on the target Windows PC after Install.ps1.
--restart exercises a real Happ restart. All routing writes use a temporary copy.
"""
import base64, hashlib, json, os, shutil, struct, subprocess, sys, tempfile, winreg
from pathlib import Path
from playwright.sync_api import sync_playwright

root = Path(__file__).resolve().parents[1]
local = Path(os.environ["LOCALAPPDATA"])
installed = local / "HappDirect"
real = local / "Happ/routing.json"
origin = json.loads((installed / "host.json").read_bytes())["allowed_origins"][0]
restart = "--restart" in sys.argv
compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"

def send(exe, name, source=origin):
    data = json.dumps({"hostname":name}).encode()
    msg = subprocess.check_output([exe, source], input=struct.pack("<I",len(data))+data, timeout=90)
    if source != origin:
        assert not msg
        return
    assert len(msg)-4 == struct.unpack("<I",msg[:4])[0]

    return json.loads(msg[4:])

def build(exe, live=False):
    subprocess.run([compiler, "/nologo", "/platform:x64", "/codepage:65001",
                    "/r:System.Management.dll", "/r:System.Web.Extensions.dll",
                    "/define:TEST"+(";LIVE_RESTART" if live else ""), "/out:"+str(exe),
                    root/"native/Host.cs", root/"native/Happ.cs"], check=True)

def browser_test(folder, exe, routes, original, target):
    ext = folder/"extension"
    shutil.copytree(installed/"extension", ext)
    manifest = json.loads((ext/"manifest.json").read_bytes())
    digest = hashlib.sha256(base64.b64decode(manifest["key"])).hexdigest()[:32]
    ext_id = "".join(chr(97+int(x,16)) for x in digest)
    assert origin == "chrome-extension://"+ext_id+"/"
    name = "local.happ_direct_test_" + os.urandom(6).hex()
    script = ext/"worker.js"
    script.write_text(script.read_text("utf-8").replace("'local.happ_direct'",repr(name)), "utf-8")
    config = json.loads((installed/"host.json").read_bytes())
    config.update(name=name, path=str(exe))
    path = folder/"host.json"
    path.write_text(json.dumps(config),"utf-8")
    registry = "Software\\Google\\Chrome\\NativeMessagingHosts\\"+name
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, registry) as key:
        winreg.SetValueEx(key,"",0,winreg.REG_SZ,str(path))
    try:
        with sync_playwright() as pw:
            ctx = pw.chromium.launch_persistent_context(folder/"chrome", channel="chromium", headless=True,
                args=[f"--disable-extensions-except={ext}",f"--load-extension={ext}"])
            try:
                worker = ctx.service_workers[0] if ctx.service_workers else ctx.wait_for_event("serviceworker")
                assert worker.url.startswith(origin)
                page = ctx.pages[0]
                page.route("**/*", lambda route: route.fulfill(body="Test"))
                page.goto("https://пример.test:8443/path?private=1#ignore")
                def click(url):
                    return worker.evaluate("""async url=>{
                      const [tab]=await chrome.tabs.query({active:true,currentWindow:true});
                      const tabId=tab.id;
                      if (!chrome.action.onClicked.hasListener(addSite)) throw Error('missing listener');
                      await addSite({id:tabId,url});
                      return [await chrome.action.getBadgeText({tabId}),await chrome.action.getTitle({tabId})]
                    }""",url)
                badge, title = click(page.url)
                print("Chrome",ascii(badge),ascii(title))
                assert badge == "✓" and "xn--e1afmkfd.test" in title
                assert (click(page.url))[0] == "="
                assert (click("chrome://settings/"))[0] == "!"
                assert (click("https://127.0.0.1/"))[0] == "!"
                expected = json.loads(original)
                expected["routings"][target]["directSites"].insert(0,"domain:xn--e1afmkfd.test")
                assert json.loads(routes.read_bytes()) == expected
            finally:
                ctx.close()
    finally:
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER,registry)

with tempfile.TemporaryDirectory() as work:
    folder = Path(work)
    exe = folder/"test.exe"
    routes = folder/"routing.json"
    original = real.read_bytes()
    shutil.copy(installed/"target.json",folder)
    target = json.loads((folder/"target.json").read_bytes())
    config = json.loads(original)
    index, = [i for i,p in enumerate(config["routings"]) if target.items() <= p.items()]
    routes.write_bytes(original)
    build(exe)
    send(exe,"test.invalid","chrome-extension://unknown/")
    for bad in ["127.0.0.1","[::1]","local","bad..test","a.test/path","*.test","a.test\n"]:
        assert "error" in send(exe,bad)
    assert routes.read_bytes() == original
    assert send(exe,"click-test.invalid")["status"]=="added"
    assert routes.with_suffix(".json.happ-direct.bak").read_bytes() == original
    assert send(exe,"www.click-test.invalid")["status"]=="exists"
    assert send(exe,"next-test.invalid")["status"]=="added"
    assert len(json.loads(routes.read_bytes())["routings"][index]["directSites"]) == len(config["routings"][index]["directSites"])+2
    for changed in [b"{",b"{}",original.replace(b'"directSites"',b'"missing"')]:
        routes.write_bytes(changed)
        assert "error" in send(exe,"click-test.invalid")
        assert routes.read_bytes()==changed
    config["routings"][index]["name"]="Other"
    routes.write_text(json.dumps(config))
    assert "error" in send(exe,"click-test.invalid")
    print("Native checks passed")
    routes.write_bytes(original)
    if restart: build(exe,True)
    browser_test(folder,exe,routes,original,index)
    assert real.read_bytes() == original
    print("Passed. Live routing file unchanged.")
