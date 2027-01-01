namespace ServiceLib.Models.Entities;

public class ServerStatItem
{
    [PrimaryKey]
    public string IndexId { get; set; }

    public long TotalUp { get; set; }

    public long TotalDown { get; set; }

    public long TodayUp { get; set; }

    public long TodayDown { get; set; }

    public long Last30DaysUp { get; set; }

    public long Last30DaysDown { get; set; }

    public long DateNow { get; set; }

    [JsonIgnore]
    public string? DailyStats { get; set; }
}
