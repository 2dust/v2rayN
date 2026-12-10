namespace ServiceLib.Models.Dto;

public partial class SubscriptionWorkflowModel : MyReactiveObject
{
    public string Id { get; init; } = string.Empty;

    public string Remarks { get; init; } = string.Empty;

    [Reactive]
    public partial bool IsSelected { get; set; }
}
