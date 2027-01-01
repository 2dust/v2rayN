using System.Globalization;
using CliWrap;
using CliWrap.Buffered;

namespace ServiceLib.Manager;

public class CoreAdminManager
{
    private static readonly Lazy<CoreAdminManager> _instance = new(() => new());
    public static CoreAdminManager Instance => _instance.Value;
    private Config _config;
    private Func<bool, string, Task>? _updateFunc;
    private int _linuxSudoPid = -1;
    private const string _tag = "CoreAdminHandler";

    public async Task Init(Config config, Func<bool, string, Task> updateFunc)
    {
        if (_config != null)
        {
            return;
        }
        _config = config;
        _updateFunc = updateFunc;

        await Task.CompletedTask;
    }

    private async Task UpdateFunc(bool notify, string msg)
    {
        await _updateFunc?.Invoke(notify, msg);
    }

    public async Task<ProcessService?> RunProcessAsLinuxSudo(string fileName, CoreInfo coreInfo, string configPath)
    {
        StringBuilder sb = new();
        sb.AppendLine("#!/bin/bash");
        var cmdLine = $"{fileName.AppendQuotes()} {string.Format(coreInfo.Arguments, Utils.GetBinConfigPath(configPath).AppendQuotes())}";

        // Passing environment variables to the sudo command, here it only xray or sing-box.
        if (coreInfo.Environment.Count > 0)
        {
            var envArgs = string.Join(" ", coreInfo.Environment.Where(kv => kv.Value.IsNotEmpty()).Select(kv => $"{kv.Key}={kv.Value.AppendQuotes()}"));
            sb.AppendLine($"exec sudo -S -- env {envArgs} {cmdLine}");
        }
        else
        {
            sb.AppendLine($"exec sudo -S -- {cmdLine}");
        }

        var shFilePath = await FileUtils.CreateLinuxShellFile("run_as_sudo.sh", sb.ToString(), true);

        var procService = new ProcessService(
            fileName: shFilePath,
            arguments: "",
            workingDirectory: Utils.GetBinConfigPath(),
            displayLog: true,
            redirectInput: true,
            environmentVars: null,
            updateFunc: _updateFunc
        );

        await procService.StartAsync(AppManager.Instance.LinuxSudoPwd);

        if (procService is null or { HasExited: true })
        {
            throw new Exception(ResUI.FailedToRunCore);
        }
        _linuxSudoPid = procService.Id;

        return procService;
    }

    // Keep local packets off physical interfaces while the core replaces its routes.
    // The set expires even if the application dies before removing the table.
    internal static Task<bool> BeginTunRestart(Guid id) => RunNft($$"""
        create table inet v2rayn_{{id:N}}
        add set inet v2rayn_{{id:N}} families { type nf_proto; flags timeout; timeout 60s; elements = { ipv4, ipv6 }; }
        add chain inet v2rayn_{{id:N}} guard { type filter hook postrouting priority filter; policy accept; }
        add rule inet v2rayn_{{id:N}} guard meta iif 0 oifname != "lo" meta nfproto @families drop
        """);

    internal static Task<bool> CancelTunRestart(Guid id) => RunNft($"delete table inet v2rayn_{id:N}");

    // A socket bound to a physical device can escape policy routing even without a TUN
    // mark. Allow the core's outbound mark, replies, on-link traffic and explicit exclusions.
    internal static Task<bool> FinishTunRestart(Guid id, ProcessService process, CoreConfigContext context,
        HashSet<IPAddress> dnsRoutes)
    {
        var mihomo = context.RunCoreType == ECoreType.mihomo;
        var table = mihomo ? "inet mihomo" : "inet sing-box";
        var device = mihomo ? "Meta" : "singbox_tun";
        var chain = $"{table} v2rayn_tun";
        var tun = context.AppConfig.TunModeItem;
        // Both cores create the table before installing their output chains.
        var rules = new StringBuilder($$"""
            list chain {{table}} {{(mihomo ? "output" : "output_udp_icmp")}}
            create chain {{chain}} { type filter hook postrouting priority filter; policy accept; }
            add rule {{chain}} meta iif != 0 return
            add rule {{chain}} oifname { "lo", "{{device}}" } return
            add rule {{chain}} meta mark 0x2024 return
            add rule {{chain}} ct direction reply return

            """);
        // Keep the destination available for the helper's process and address match.
        // sing-box otherwise rewrites every DNS destination to the same TUN gateway.
        foreach (var group in dnsRoutes.GroupBy(ip => ip.AddressFamily))
        {
            var family = group.Key == AddressFamily.InterNetwork ? "ip" : "ip6";
            var match = $"{family} daddr {{ {string.Join(", ", group)} }} meta l4proto {{ tcp, udp }} th dport 53";
            rules.AppendLine(CultureInfo.InvariantCulture, $"insert rule {table} output {match} return");
            rules.AppendLine(CultureInfo.InvariantCulture, $"insert rule {table} output_udp_icmp meta mark != 0x2024 {match} meta mark set 0x2023 return");
        }
        foreach (var address in tun.RouteExcludeAddress ?? [])
        {
            // Only emit canonical CIDRs into the privileged command.
            if (IPNetwork.TryParse(address, out var net))
            {
                var family = net.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? "ip" : "ip6";
                rules.AppendLine(CultureInfo.InvariantCulture, $"add rule {chain} {family} daddr {net} return");
            }
        }
        // Check DNS before LAN exceptions so a local gateway cannot receive fallback queries.
        rules.AppendLine(CultureInfo.InvariantCulture, $"add rule {chain} meta l4proto {{ tcp, udp }} th dport {{ 53, 853 }} drop");
        rules.AppendLine(CultureInfo.InvariantCulture, $"add rule {chain} ip daddr @inet4_local_address_set return");
        if (mihomo)
        {
            // Mihomo omits this set on IPv4-only links. "add" preserves an existing set.
            rules.AppendLine(CultureInfo.InvariantCulture, $"add set {table} inet6_local_address_set {{ type ipv6_addr; flags interval; }}");
        }
        if (mihomo || context.RouteIPv6)
        {
            rules.AppendLine(CultureInfo.InvariantCulture, $"add rule {chain} ip6 daddr @inet6_local_address_set return");
        }
        rules.Append(CultureInfo.InvariantCulture, $$"""
            add rule {{chain}} ip daddr { 169.254.0.0/16, 224.0.0.0/4, 255.255.255.255 } return
            add rule {{chain}} ip6 daddr { fe80::/10, ff00::/8 } return
            add rule {{chain}} meta l4proto { tcp, udp, icmp, ipv6-icmp } drop
            delete table inet v2rayn_{{id:N}}
            """);
        return RunNft(rules.ToString(), process);
    }

    private static async Task<bool> RunNft(string rules, ProcessService? process = null)
    {
        var nft = File.Exists("/usr/sbin/nft") ? "/usr/sbin/nft" : "/usr/bin/nft";
        try
        {
            using var timeout = new CancellationTokenSource(Global.LocalFetch);
            var command = Cli.Wrap("/usr/bin/sudo")
                .WithArguments(["-S", "--", nft, rules])
                .WithValidation(CommandResultValidation.None);
            // The core creates its table asynchronously. Never create it on its behalf.
            for (var attempt = 0; File.Exists(nft) && process?.HasExited != true; attempt++)
            {
                var result = await command.WithStandardInputPipe(PipeSource.FromString(AppManager.Instance.LinuxSudoPwd))
                    .ExecuteBufferedAsync(timeout.Token);
                if (result.IsSuccess)
                {
                    return true;
                }
                if (process == null || attempt == 4)
                {
                    Logging.SaveLog($"{_tag}: {result.StandardError}");
                    break;
                }
                await Task.Delay(100 * (attempt + 1), timeout.Token);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        return false;
    }

    public async Task KillProcessAsLinuxSudo()
    {
        if (_linuxSudoPid < 0)
        {
            return;
        }

        try
        {
            var shellFileName = Utils.IsMacOS() ? Global.KillAsSudoOSXShellFileName : Global.KillAsSudoLinuxShellFileName;
            var shFilePath = await FileUtils.CreateLinuxShellFile("kill_as_sudo.sh", EmbedUtils.GetEmbedText(shellFileName), true);
            if (shFilePath.Contains(' '))
            {
                shFilePath = shFilePath.AppendQuotes();
            }
            var arg = new List<string>() { "-c", $"sudo -S {shFilePath} {_linuxSudoPid}" };
            var result = await Cli.Wrap(Global.LinuxBash)
                .WithArguments(arg)
                .WithStandardInputPipe(PipeSource.FromString(AppManager.Instance.LinuxSudoPwd))
                .ExecuteBufferedAsync();

            await UpdateFunc(false, result.StandardOutput.ToString());

            await Task.Delay(1000); // Wait for a second to ensure the process is killed
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        _linuxSudoPid = -1;
    }
}
