# Installs the app and uses it as a person would: logs in, connects, and closes it.
# A Python script and an Xray on this computer play the API and the server.
# With -Folder it uses the app there, without the setup and without Tun mode: that is for the
# 32-bit app, whose setup and Tun mode are for a 32-bit Windows only.
param([string] $Folder)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$root = (Get-Location).Path
New-Item -ItemType Directory -Force pictures | Out-Null

if ($Folder) {
    $app = (Resolve-Path $Folder).Path
} else {
    $setup = Start-Process "$root\out\GoodPingVPN-setup-x64.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -Wait -PassThru
    if ($setup.ExitCode -ne 0) { throw "setup ended with $($setup.ExitCode)" }
    $app = "$env:ProgramFiles\GoodPing VPN"
}
Get-ChildItem $app | Format-Table Name, Length

$id = '01234567-89ab-cdef-0123-456789abcdef'
$mask = '{"network":"raw","finalmask":{"tcp":[{"type":"whisper","settings":{}}]}}'
@"
{"log":{"access":"$($root.Replace('\','/'))/server.log"},
 "inbounds":[{"listen":"127.0.0.1","port":25353,"protocol":"vless","settings":{"clients":[{"id":"$id"}],"decryption":"none"},"streamSettings":$mask}],
 "outbounds":[{"protocol":"freedom"}]}
"@ | Set-Content server.json
$server = Start-Process "$app\bin\xray.exe" "run -c `"$root\server.json`"" -PassThru -WindowStyle Hidden

$expire = [DateTimeOffset]::UtcNow.AddDays(17.5).ToUnixTimeSeconds()
@"
import http.server, json, os, shutil
def config(kind, name, port=25353):
    return {"type": kind, "remarks": name, "outbounds": [
        {"tag": "proxy", "protocol": "vless", "settings": {"address": "127.0.0.1", "port": port, "id": "$id", "encryption": "none"}, "streamSettings": json.loads('$mask')},
        {"tag": "direct", "protocol": "freedom"}],
        "routing": {"rules": [{"ip": ["geoip:ir"], "outboundTag": "direct"}, {"network": "tcp,udp", "outboundTag": "proxy"}]}}
class Api(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        state = json.load(open(r"$root\state.json"))
        if self.path == "/other":
            return self.answer(200, b"http://127.0.0.1:8099\n")
        if self.path == "/setup.exe":
            with open(r"$root\out\GoodPingVPN-setup-x64.exe", "rb") as file:
                self.send_response(200)
                self.send_header("Content-Length", str(os.path.getsize(file.name)))
                self.end_headers()
                return shutil.copyfileobj(file, self.wfile)
        answer = {"update": {"windows": {"version": state["version"], "required": state["required"],
            "links": {"x64": "http://127.0.0.1:8099/setup.exe", "x86": None}}}}
        if self.path == "/app":
            return self.answer(200, json.dumps(answer).encode())
        if self.path != "/app?email=ali4821":
            return self.answer(404, b"user not found")
        answer["account"] = {"email": "ali4821", "blocked": state["blocked"], "upload": 0, "download": 62277025792, "total": 107374182400, "expire": $expire}
        answer["servers"] = [] if state["blocked"] else [config("vip", n) for n in ("\U0001F310 VIP-A1", "\U0001F310 VIP-A2", "\u26A1 VIP-A3", "\U0001F512 VIP-Secure", "\U0001F1F3\U0001F1F1 VIP-Netherlands")] + [config("vip", "VIP-Off", 9), config("nim", "Nim1"), config("nim", "Nim2")]
        self.answer(200, json.dumps(answer).encode())
    def answer(self, status, body):
        self.send_response(status)
        self.end_headers()
        self.wfile.write(body)
http.server.ThreadingHTTPServer(("127.0.0.1", 8099), Api).serve_forever()
"@ | Set-Content api.py
function Set-Api($blocked, $version, $required) {
    @{ blocked = $blocked; version = $version; required = $required } | ConvertTo-Json | Set-Content "$root\state.json"
}
Set-Api $false '1.0' $false
$api = Start-Process python "`"$root\api.py`"" -PassThru -WindowStyle Hidden
# Nobody answers at the first address, so the app has to read the other one.
'http://10.255.255.1', 'http://127.0.0.1:8099/other' | Set-Content "$app\api.txt"

function Take-Picture($name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $picture = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    [System.Drawing.Graphics]::FromImage($picture).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $picture.Save("$root\pictures\$name.png")
}
$ui = [System.Windows.Automation.AutomationElement]
function Find($name, $pattern) {
    $condition = New-Object System.Windows.Automation.PropertyCondition $ui::NameProperty, $name
    foreach ($i in 1..100) {
        $found = $script:window.FindAll('Descendants', $condition) | Where-Object { -not $_.Current.IsOffscreen -and (-not $pattern -or $_.GetSupportedPatterns() -contains $pattern) } | Select-Object -Last 1
        if ($found) { return $found }
        Start-Sleep -Milliseconds 300
    }
    Take-Picture 'app-9-missing'
    $script:window.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { Write-Host $_.Current.ControlType.ProgrammaticName '|' $_.Current.Name '|' $_.Current.IsOffscreen '|' (($_.GetSupportedPatterns() | ForEach-Object ProgrammaticName) -join ' ') }
    throw "'$name' is not on the screen"
}
function Press($name) {
    $pattern = [System.Windows.Automation.InvokePattern]::Pattern
    (Find $name $pattern).GetCurrentPattern($pattern).Invoke()
}
function Switch-On($name) {
    $pattern = [System.Windows.Automation.TogglePattern]::Pattern
    (Find $name $pattern).GetCurrentPattern($pattern).Toggle()
}
function Get-Proxy {
    $key = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    if ($key.ProxyEnable) { $key.ProxyServer } else { '' }
}
function Assert($ok, $what) {
    if (-not $ok) { Take-Picture 'app-9-failed'; throw "not true: $what" }
    Write-Host "ok: $what"
}

$process = Start-Process "$app\GoodPingVPN.exe" -PassThru
foreach ($i in 1..100) {
    $process.Refresh()
    if ($process.MainWindowHandle -ne 0) { break }
    Start-Sleep -Milliseconds 200
}
$window = $ui::FromHandle($process.MainWindowHandle)
$box = $window.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition $ui::ControlTypeProperty, ([System.Windows.Automation.ControlType]::Edit)))
$box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('ali4821@goodping.com')
Take-Picture 'app-1-login'
Press 'ورود'
$clock = [System.Diagnostics.Stopwatch]::StartNew()
Find 'VIP-Off' | Out-Null
Write-Host "logged in through the other address after $([int]$clock.Elapsed.TotalSeconds) s"
Assert ($clock.Elapsed.TotalSeconds -gt 3 -and $clock.Elapsed.TotalSeconds -lt 9) 'after four seconds'
'http://127.0.0.1:8099' | Set-Content "$app\api.txt"
Press 'تست پینگ همه'
Find 'جواب نداد' | Out-Null
Take-Picture 'app-1-tested'
foreach ($i in 1..3) {
    if ($i -gt 1) { Press 'تست پینگ همه'; Start-Sleep 1; Find 'جواب نداد' | Out-Null }
    $pings = $window.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match '^\d+ ms$' }
    Write-Host "pings: $pings"
    Assert (@($pings | Where-Object { [int]($_ -replace '\D') -gt 300 }).Count -eq 0) 'the pings are those of the servers, not of the app'
}
Assert (@($pings).Count -eq 5) 'every server but the silent one has a ping'
Press 'اتصال'
Find 'متصل' | Out-Null
Take-Picture 'app-2-connected'
Assert ((Get-Proxy) -like '127.0.0.1:*') 'connected: Windows uses the proxy'
$page = curl.exe -s -o NUL -w '%{http_code}' -x "http://$(Get-Proxy)" https://www.cloudflare.com/cdn-cgi/trace
Assert ($page -eq '200') 'a page comes through the proxy'

if (-not $Folder) {
Switch-On 'Tun mode'
Start-Sleep 1
Find 'متصل' | Out-Null
Assert (Get-NetAdapter -Name singbox_tun) 'Tun mode: the adapter is there'
$before = (Select-String ' accepted ' server.log).Count
$page = curl.exe -s -o NUL -w '%{http_code}' --noproxy '*' https://www.cloudflare.com/cdn-cgi/trace
Assert ($page -eq '200') 'a page comes without the proxy'
Assert ((Select-String ' accepted ' server.log).Count -gt $before) 'and it came through the server'
Take-Picture 'app-3-tun'
}

# Killed: the cores end with it, and the next start gives the proxy back.
Stop-Process $process -Force
Start-Sleep 2
Assert (@(Get-Process sing-box -ErrorAction Ignore).Count -eq 0) 'killed: sing-box ends with the app'
Assert (@(Get-Process xray).Count -eq 1) 'and so does its Xray'
Assert ((Get-Proxy) -ne '') 'the proxy is left behind'
$process = Start-Process "$app\GoodPingVPN.exe" -PassThru
Start-Sleep 6
Assert ((Get-Proxy) -eq '') 'started again: the proxy is gone'
$process.Refresh()
$window = $ui::FromHandle($process.MainWindowHandle)
Press 'اتصال'
Find 'متصل' | Out-Null

# A second start only shows the first one.
$second = Start-Process "$app\GoodPingVPN.exe" -PassThru
$second.WaitForExit(5000) | Out-Null
Assert $second.HasExited 'the app runs once'

Press 'تنظیمات'
Find '۱۸' | Out-Null
Take-Picture 'app-4-settings'

Set-Api $true '1.0' $false
Press 'برگشت'
Press 'تنظیمات'
Find 'حساب شما مسدود شده است' | Out-Null
Assert ((Get-Proxy) -eq '') 'banned: disconnected'
Take-Picture 'app-6-banned'
Press 'بستن'
Set-Api $false '1.0' $false
Press 'برگشت'
Press 'اتصال'
Find 'متصل' | Out-Null
Assert ((Get-Proxy) -ne '') 'not banned any more: connected'

if (-not $Folder) {
    Set-Api $false '9.8' $false
    Press 'تنظیمات'
    Find 'نسخه‌ی جدید آماده است' | Out-Null
    Take-Picture 'app-7-update'
    Press 'بعداً آپدیت می‌کنم'
    Find 'آپدیت به v9.8' | Out-Null
    Assert ((Get-Proxy) -ne '') 'postponed: still connected'

    Set-Api $false '9.9' $true
    Press 'برگشت'
    Press 'تنظیمات'
    Find 'باید برنامه را آپدیت کنید' | Out-Null
    Assert ((Get-Proxy) -eq '') 'a required update: disconnected'
    Take-Picture 'app-8-required'
    Remove-Item "$app\SOURCE.txt"
    Press 'آپدیت'
    Set-Api $false '1.0' $false
    $process.WaitForExit(60000) | Out-Null
    Assert $process.HasExited 'the app makes room for the update'
    foreach ($i in 1..120) {
        $process = Get-Process GoodPingVPN -ErrorAction Ignore | Select-Object -First 1
        if ($process -and $process.MainWindowHandle -ne 0) { break }
        Start-Sleep -Milliseconds 500
    }
    Assert $process 'and is opened again by it'
    Assert ($process.Path -eq "$app\GoodPingVPN.exe") 'from the same place'
    Assert (Test-Path "$app\SOURCE.txt") 'the setup has written the files'
    $window = $ui::FromHandle($process.MainWindowHandle)
    Press 'اتصال'
    Find 'متصل' | Out-Null
    Take-Picture 'app-8-updated'
    Assert ((Get-Proxy) -ne '') 'updated: logged in as before, and connects'
}
if ($Folder) { Press 'تنظیمات' }
Press 'خروج از حساب'
Start-Sleep 1
Take-Picture 'app-5-logout'
Press 'خروج از حساب'
Find 'ورود' | Out-Null
Assert ((Get-Proxy) -eq '') 'logged out: Windows has its own settings back'
Assert (@(Get-Process sing-box -ErrorAction Ignore).Count -eq 0) 'and the cores have ended'
$text = Get-Content "$env:LOCALAPPDATA\GoodPing VPN\settings.json" -Raw
Write-Host $text
Assert ($text -notmatch $id) 'nothing about the servers is on the disk'
Press 'بستن'
$process.WaitForExit(5000) | Out-Null
Assert $process.HasExited 'the app closes'
Stop-Process $server, $api -Force
