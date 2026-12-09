using SmsGateway.Application;

namespace SmsGateway.UnitTests;

public sealed class ArchitectureTests
{
    [Fact]
    public void ApplicationDoesNotReferenceHostingOrPersistence()
    {
        var references = typeof(GatewayContract).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name is { } name &&
            (name.StartsWith("SmsGateway.Web", StringComparison.Ordinal) ||
             name.StartsWith("SmsGateway.Infrastructure", StringComparison.Ordinal) ||
             name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)));
    }
}
