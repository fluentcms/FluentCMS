using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
            options.PostConfigure<IServiceProvider>((rendering, provider) =>
                rendering.Routes.Log = provider.GetService<ILoggerFactory>() is { } logs
                    ? (logs.CreateLogger<ContentRoutes>(), provider.GetRequiredService<WarnedFailures>())
                    : null);
            services.AddSingleton<IValidateOptions<RenderingOptions>>(new RenderingOptionsValidator());
            services.AddSingleton<RichTextLoaderState>();
            services.AddSingleton<WarnedFailures>();
            services.AddSingleton<SitemapMapped>();
            services.AddTransient(provider => new RichTextLoader(
                provider,
                provider.GetRequiredService<IOptions<RenderingOptions>>(),
                provider.GetRequiredService<RichTextLoaderState>(),
                provider.GetRequiredService<WarnedFailures>(),
                provider.GetRequiredService<ILogger<RichTextLoader>>()));
            AddPreview(services);
            services.AddSingleton<WebhookMapped>();
            services.Configure<OutputCacheOptions>(cache => cache.AddBasePolicy(new WebhookCachePolicy()));
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        return services;
    }

    private static void AddPreview(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddHttpClient(PreviewReader.ClientName);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PreviewMapped>();
        services.AddScoped<PreviewReader>();
        services.AddScoped<IPreviewContext, PreviewContext>();
        services.AddTransient<IStartupFilter, PreviewHeaders>();
        services.Configure<OutputCacheOptions>(cache => cache.AddBasePolicy(new PreviewCachePolicy()));
    }
}
