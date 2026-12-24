namespace ServiceLib.Models.Dto;

public class ServerSpeedItem : ServerStatItem
{
    public long ProxyUp { get; set; }

    public long ProxyDown { get; set; }

    public long DirectUp { get; set; }

    public long DirectDown { get; set; }

    /// <summary>
    /// Nodes that routing rules point to directly, their traffic is included in ProxyUp and ProxyDown
    /// </summary>
    public List<ServerSpeedItem> RoutedServers { get; set; } = [];
}

public class TrafficItem
{
    public ulong Up { get; set; }

    public ulong Down { get; set; }
}
