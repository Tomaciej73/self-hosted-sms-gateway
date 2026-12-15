using Microsoft.AspNetCore.DataProtection;

namespace SmsGateway.Infrastructure.Email;

public sealed class EmailProtection(IDataProtectionProvider provider)
{
    public IDataProtector Transport(Guid id) => provider.CreateProtector("Mail.SmtpCredential.v1", id.ToString("N"));
    public IDataProtector Message(Guid id) => provider.CreateProtector("Mail.QueuedMessage.v1", id.ToString("N"));
    public IDataProtector Authority => provider.CreateProtector("Mail.SubmissionAuthority.v1");
}
