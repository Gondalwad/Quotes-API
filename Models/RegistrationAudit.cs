namespace QuotesApi.Models;

/// <summary>
/// One registration, as recorded by AuditWorker. UserId is not a foreign
/// key: the audit must remain when the user is deleted.
/// </summary>
public class RegistrationAudit
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public DateTimeOffset RegisteredAt { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}
