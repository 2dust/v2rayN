namespace ServiceLib.Models.Dto;

public partial class ClashProxyModel : ReactiveObject
{
    public string Name { get; set; }

    [Reactive] public partial string Type { get; set; }

    [Reactive] public partial string? Now { get; set; }

    [Reactive] public partial int Delay { get; set; }

    [Reactive] public partial string? DelayName { get; set; }

    [Reactive] public partial bool IsActive { get; set; }
}
