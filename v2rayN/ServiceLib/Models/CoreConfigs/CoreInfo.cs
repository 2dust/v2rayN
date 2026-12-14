namespace ServiceLib.Models.CoreConfigs;

public class CoreInfo
{
    public ECoreType CoreType { get; set; }
    public List<string>? CoreExes { get; set; }
    public string? Arguments { get; set; }
    public string? Url { get; set; }
    public string? ReleaseApiUrl { get; set; }
    public string? GitInfoRefsUrl { get; set; }
    public string? DownloadUrlWin64 { get; set; }
    public string? DownloadUrlWinArm64 { get; set; }
    public string? DownloadUrlLinux64 { get; set; }
    public string? DownloadUrlLinuxArm64 { get; set; }
    public string? DownloadUrlLinuxRiscV64 { get; set; }
    public string? DownloadUrlLinuxLoong64 { get; set; }
    public string? DownloadUrlOSX64 { get; set; }
    public string? DownloadUrlOSXArm64 { get; set; }
    public SemanticVersion? LockedMaxVersion { get; set; }
    public string? Match { get; set; }
    public string? VersionArg { get; set; }
    public bool AbsolutePath { get; set; }
    public IReadOnlyDictionary<string, string?> Environment { get; set; } = new Dictionary<string, string?>();

    public string? GetLinuxDownloadUrl(Architecture architecture) => architecture switch
    {
        Architecture.Arm64 => DownloadUrlLinuxArm64,
        Architecture.RiscV64 => DownloadUrlLinuxRiscV64,
        Architecture.LoongArch64 => DownloadUrlLinuxLoong64,
        Architecture.X64 => DownloadUrlLinux64,
        _ => null,
    };
}
