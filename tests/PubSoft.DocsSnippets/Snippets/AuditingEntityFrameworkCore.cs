using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing.EntityFrameworkCore;

namespace PubSoft.DocsSnippets;

internal static class AuditingEntityFrameworkCoreSnippets
{
    internal static void Register(IServiceCollection services)
    {
        services.AddPubSoftEfCoreAuditPersistence<DocDbContext>();
    }

    internal static void Model(ModelBuilder b)
    {
        b.ConfigurePubSoftAuditPersistence();
    }
}
