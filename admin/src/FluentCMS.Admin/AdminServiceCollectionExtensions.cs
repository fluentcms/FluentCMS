using FluentCMS.Admin.Accessibility;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin;

internal static class AdminServiceCollectionExtensions
{
    public static IServiceCollection AddAdminLocalization(this IServiceCollection services, InterfaceCulture culture, FormatService formats)
    {
        services.AddLocalization();
        services.AddTransient<IStringLocalizer<AdminResources>, AdminTextLocalizer>();
        services.AddSingleton(culture);
        services.AddSingleton(formats);
        services.AddSingleton<IAdminFormats>(provider => provider.GetRequiredService<FormatService>());
        return services;
    }

    public static IServiceCollection AddAdminAccessibility(this IServiceCollection services)
    {
        services.AddSingleton<DocumentInterop>();
        // Scoped, as the library's toast service is, whose live regions read an announcement out.
        services.AddScoped<IAnnouncer, Announcer>();
        services.AddSingleton<IFocusService, FocusService>();
        services.AddSingleton<NavigationFocus>();
        return services;
    }
}
