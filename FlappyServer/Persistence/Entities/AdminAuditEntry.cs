namespace FlappyServer.Persistence.Entities;

public sealed class AdminAuditEntry
{
    public long Id { get; set; }
    public DateTime WhenUtc { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string Fields { get; set; } = "";
    public string Result { get; set; } = "Pending";
}
