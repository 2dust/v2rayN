namespace ServiceLib.Models.Dto;

public class ServerSpeedItem : ServerStatItem
{
    public long ProxyUp { get; set; }

    public long ProxyDown { get; set; }

    public long DirectUp { get; set; }

    public long DirectDown { get; set; }

    public List<NodeTrafficDelta>? NodeTraffic { get; set; }

    public bool IsNodeStat { get; set; }
}

public record NodeTrafficDelta(string IndexId, long Up, long Down);

public class TrafficItem
{
    public ulong Up { get; set; }

    public ulong Down { get; set; }
}
