# Installs the app and uses it as a person would: logs in, connects, and closes it.
# Two Python scripts and an Xray on this computer play the API and the server.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$root = (Get-Location).Path
New-Item -ItemType Directory -Force pictures | Out-Null

$setup = Start-Process "$root\out\GoodPingVPN-setup.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -Wait -PassThru
if ($setup.ExitCode -ne 0) { throw "setup ended with $($setup.ExitCode)" }
$app = "$env:ProgramFiles\GoodPing VPN"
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
import http.server, json
def config(kind, name, port=25353):
    return {"type": kind, "remarks": name, "outbounds": [
        {"tag": "proxy", "protocol": "vless", "settings": {"address": "127.0.0.1", "port": port, "id": "$id", "encryption": "none"}, "streamSettings": json.loads('$mask')},
        {"tag": "direct", "protocol": "freedom"}],
        "routing": {"rules": [{"ip": ["geoip:ir"], "outboundTag": "direct"}, {"network": "tcp,udp", "outboundTag": "proxy"}]}}
class Api(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        body = json.dumps([config("vip", n) for n in ("\U0001F310 VIP-A1", "\U0001F310 VIP-A2", "\u26A1 VIP-A3", "\U0001F512 VIP-Secure", "\U0001F1F3\U0001F1F1 VIP-Netherlands")] + [config("vip", "VIP-Off", 9), config("nim", "Nim1"), config("nim", "Nim2")]).encode()
        self.send_response(200 if "email=ali4821" in self.path else 404)
        self.send_header("Subscription-Userinfo", "upload=0; download=62277025792; total=107374182400; expire=$expire")
        self.end_headers()
        self.wfile.write(body)
http.server.HTTPServer(("127.0.0.1", 8099), Api).serve_forever()
"@ | Set-Content api.py
$api = Start-Process python "`"$root\api.py`"" -PassThru -WindowStyle Hidden
'http://127.0.0.1:8099' | Set-Content "$app\api.txt"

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
Find 'VIP-Off' | Out-Null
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

Switch-On 'Tun mode'
Start-Sleep 1
Find 'متصل' | Out-Null
Assert (Get-NetAdapter -Name singbox_tun) 'Tun mode: the adapter is there'
$before = (Select-String ' accepted ' server.log).Count
$page = curl.exe -s -o NUL -w '%{http_code}' --noproxy '*' https://www.cloudflare.com/cdn-cgi/trace
Assert ($page -eq '200') 'a page comes without the proxy'
Assert ((Select-String ' accepted ' server.log).Count -gt $before) 'and it came through the server'
Take-Picture 'app-3-tun'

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
