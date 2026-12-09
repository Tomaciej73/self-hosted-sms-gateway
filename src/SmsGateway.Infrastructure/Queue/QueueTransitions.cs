using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Queue;

internal static class QueueTransitions
{
    public static void Change(GatewayDbContext db, SmsMessage message, SmsStatus state, string reason, DateTime now)
    {
        message.Status = state;
        message.UpdatedAt = now;
        if (state == SmsStatus.Failed)
            message.FailedAt ??= now;
        db.SmsStatusChanges.Add(new SmsStatusChange
        {
            SmsMessageId = message.Id, Status = state, Timestamp = now, Reason = reason
        });
    }

    public static void Audit(
        GatewayDbContext db, string actorType, string actorId, string action, string type, string id, DateTime now, string? metadata = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            ActorType = actorType, ActorId = actorId, EventType = action, ResourceType = type,
            ResourceId = id, Timestamp = now, SanitizedMetadata = metadata
        });
}
