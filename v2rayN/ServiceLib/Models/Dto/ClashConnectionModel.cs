namespace ServiceLib.Models.Dto;

public partial class ClashConnectionModel : ReactiveObject
{
    public string? Id { get; set; }

    [Reactive] public partial string? Network { get; set; }

    [Reactive] public partial string? Type { get; set; }

    [Reactive] public partial string? Host { get; set; }

    [Reactive] public partial ulong Upload { get; set; }

    [Reactive] public partial ulong Download { get; set; }

    [Reactive] public partial string? UploadTraffic { get; set; }

    [Reactive] public partial string? DownloadTraffic { get; set; }

    [Reactive] public partial double Time { get; set; }

    [Reactive] public partial string? Elapsed { get; set; }

    [Reactive] public partial string? Chain { get; set; }

    [Reactive] public partial string? ProcessPath { get; set; }

    [Reactive] public partial bool IsClosed { get; set; }
}
