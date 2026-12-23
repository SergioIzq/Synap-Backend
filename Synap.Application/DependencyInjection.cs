using MediatR;
using Microsoft.Extensions.DependencyInjection;
using SergioIzq.Application.Kernel.DependencyInjection;
using Synap.Application.Features.Assistant.Agent;

namespace Synap.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));

        services.AddMarkedServices(typeof(DependencyInjection).Assembly);
        services.AddKernelDependencyOrchestration();

        services.AddScoped<AssistantAgent>();
        services.AddScoped<AiUsageRecorder>();
        services.AddScoped<Features.Kash.KashNoticesReader>();
        services.AddScoped<Features.Kash.KashFinancesReader>();
        services.AddScoped<Features.Kash.KashWeekReader>();
        services.AddScoped<Features.Kash.KashGoalsReader>();
        services.AddScoped<Features.Briefing.BriefingContentService>();
        services.AddScoped<Features.Briefing.IDormantNotePicker, Features.Briefing.DormantNotePicker>();

        return services;
    }
}
