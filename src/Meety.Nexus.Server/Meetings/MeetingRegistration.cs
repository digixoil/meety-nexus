using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Nexus.Server.Meetings;

public static class MeetingRegistration
{
    public static void AddMeetings(this IServiceCollection services)
    {
        // The sign-in adds it as well. What replaces parts of it has to come afterwards.
        services.AddDataProtection();
        services.AddSingleton<ProtectionKeys>();
        services.AddSingleton<IDataProtectionProvider>(provider => provider.GetRequiredService<ProtectionKeys>());

        // While starting, the framework would create a key of its own in the home folder.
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
        services.AddSingleton(new WatchTimes());
        services.AddHostedService<MeetingWatcher>();
    }
}
