using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Nexus.Server.Meetings;

public static class MeetingRegistration
{
    public static void AddMeetings(this IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName("meety-nexus").PersistKeysToDbContext<NexusDbContext>();

        // The framework would read the keys while starting. On a new database the table does not
        // exist yet, so every installation would begin with an error in the log.
        foreach (ServiceDescriptor early in services
            .Where(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Assembly == typeof(DataProtectionOptions).Assembly).ToList())
        {
            services.Remove(early);
        }

        services.AddSingleton<MeetingLinks>();
        services.AddSingleton<MeetyClient>();
        services.AddSingleton<MeetingJoining>();
        services.AddSingleton<MeetingWakeUp>();
        services.AddSingleton<INotifier>(provider => provider.GetRequiredService<MeetingWakeUp>());
        services.AddHostedService<MeetingWorker>();
    }
}
