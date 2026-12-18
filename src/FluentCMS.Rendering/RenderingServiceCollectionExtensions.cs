using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

public static class RenderingServiceCollectionExtensions
{
    // Binds FluentCms:Rendering, then applies configure, normalises the origin and the locales, and validates the result at start.
    public static IServiceCollection AddFluentCmsRendering(this IServiceCollection services, Action<RenderingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = services.AddOptions<RenderingOptions>();

        // A second call only configures, so the section's locales are not bound twice.
        if (!services.Any(service => service.ServiceType == typeof(IValidateOptions<RenderingOptions>) && service.ImplementationInstance is RenderingOptionsValidator))
        {
            options.BindConfiguration(RenderingOptions.Section).PostConfigure(RenderingOptionsValidator.Normalize).ValidateOnStart();
            services.AddSingleton<IValidateOptions<RenderingOptions>>(new RenderingOptionsValidator());
            services.AddSingleton<RichTextLoaderState>();
            services.AddTransient(provider => new RichTextLoader(
                provider,
                provider.GetRequiredService<IOptions<RenderingOptions>>(),
                provider.GetRequiredService<RichTextLoaderState>(),
                provider.GetRequiredService<ILogger<RichTextLoader>>()));
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        return services;
    }
}
