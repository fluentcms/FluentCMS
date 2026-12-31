using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentCMS.Admin.Hosting;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Data.PostgreSql;
using FluentCMS.Data.Sqlite;
using FluentCMS.Data.SqlServer;
using FluentCMS.Diagnostics;
using FluentCMS.Plugins.AiAssist;
using FluentCMS.Plugins.ContentTypes;
using FluentCMS.Plugins.GraphQL;
using FluentCMS.Plugins.Mcp;
using FluentCMS.Plugins.Media;
using FluentCMS.Plugins.Media.S3;
using FluentCMS.Plugins.MultiSite;
using FluentCMS.Plugins.Search;
using FluentCMS.Plugins.Webhooks;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Samples.Blog;
using FluentCMS.Schema;
using Microsoft.AspNetCore.DataProtection;

namespace FluentCMS.Host;

// The application of the Docker image, set up from configuration alone, so environment variables are enough.
public static class ReferenceHost
{
    public const string SchemaVariable = "FLUENTCMS_SCHEMA";
    public const string SampleVariable = "FLUENTCMS_SAMPLE";
    public const string ProviderKey = "FluentCms:Database:Provider";
    public const string ConnectionStringName = "FluentCms";
    public const string BlogSampleName = "blog";
    public const string KeyRingCertificatePathKey = "FluentCms:DataProtection:Certificate:Path";
    public const string KeyRingCertificatePasswordKey = "FluentCms:DataProtection:Certificate:Password";
    public const string PreviousKeyRingCertificatesSection = "FluentCms:DataProtection:PreviousCertificates";
    public const string MediaS3Section = "FluentCms:Media:S3";

    public static WebApplication Build(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var configuration = builder.Configuration;
        var blog = UsesBlogSample(configuration[SampleVariable]);
        var file = configuration[SchemaVariable];
        var s3 = configuration.GetSection(MediaS3Section);

        // Built with the registry of the container, so that a schema file can use the field types of plugins, such as media.
        builder.Services.AddSingleton(services => BuildSchema(file, blog, services.GetRequiredService<IFieldTypeRegistry>()));
        ProtectKeyRing(builder.Services, configuration);
        builder.Services.AddFluentCms(cms =>
        {
            var sqlite = UseDatabase(cms, configuration, builder.Environment);
            cms.UseContentMigrations(typeof(ReferenceHost).Assembly);
            // Any key of the section moves new uploads to the bucket, so that a section with a missing bucket stops the host
            // at start rather than leaving uploads on the local disk.
            cms.AddPlugin<MediaPlugin>(media =>
            {
                if (s3.Exists())
                {
                    media.UseS3(s3);
                }
            });
            cms.AddPlugin<WebhooksPlugin>();
            cms.AddPlugin<McpPlugin>();
            cms.AddPlugin<MultiSitePlugin>();
            cms.AddPlugin<GraphQLPlugin>();
            cms.AddPlugin<AiAssistPlugin>();
            cms.AddPlugin<SearchPlugin>();
            // For no type, so that an upgrade blocks no publish: an administrator gives it to a type in the settings.
            cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
                .Stage("draft", "Draft")
                .Stage("review", "In review")
                .Stage("approved", "Approved", stage => stage.RequiredForPublish())
                .Transition("submit", "draft", "review", transition => transition.ForAuthors().AllowAgents())
                .Transition("approve", "review", "approved")
                .Transition("reject", "review", "draft", transition => transition.CommentRequired())
                .AgentDraftStage("review")));
            cms.AddPlugin<ContentTypesPlugin>();

            // On unless FluentCms:Admin:Enabled is false: the admin client is registered and the app served at /admin.
            cms.AddAdmin();

            // Types that are data have no compiled migrations, so on SQLite their tables follow the schema at start (Q2).
            // A server database changes only when an operator runs `fluentcms schema apply` (decision 55).
            if (sqlite && (blog || !string.IsNullOrWhiteSpace(file)))
            {
                cms.AllowSchemaSyncOutsideDevelopment();
            }

            if (blog)
            {
                cms.AddBlogSample();
            }
        });

        var app = builder.Build();

        // Now rather than at first use, so that an invalid schema file stops the host before it starts.
        app.Services.GetRequiredService<SchemaModel>();
        app.UseFluentCms();
        app.MapFluentCms();
        app.MapFluentCmsAdmin();

        // Off outside Development unless FluentCms:OpenApi:Enabled is true, since the document names every type and field.
        app.MapFluentCmsOpenApi();
        return app;
    }

    private static bool UsesBlogSample(string? sample) => sample?.Trim() switch
    {
        null or "" => false,
        var name when string.Equals(name, BlogSampleName, StringComparison.OrdinalIgnoreCase) => true,
        _ => throw new ReferenceHostException(ReferenceHostErrorCodes.UnknownSample, $"{SampleVariable} is '{sample}'; the one sample is '{BlogSampleName}'."),
    };

    // A file that is there but invalid stops the host with the FCMS12xx codes of SchemaBuilder.
    private static SchemaModel BuildSchema(string? file, bool blog, IFieldTypeRegistry fieldTypes)
    {
        var schema = new SchemaBuilder(fieldTypes);
        if (blog)
        {
            foreach (var type in BlogSample.ContentTypes)
            {
                schema.AddContentType(type);
            }
        }

        if (!string.IsNullOrWhiteSpace(file))
        {
            try
            {
                schema.LoadSchemaFile(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ReferenceHostException(ReferenceHostErrorCodes.SchemaFileNotFound, $"{SchemaVariable} names {file}, which does not exist or cannot be read: {exception.Message}");
            }
        }

        return schema.Build();
    }

    // Whether the provider is SQLite.
    private static bool UseDatabase(FluentCmsBuilder cms, ConfigurationManager configuration, IWebHostEnvironment environment)
    {
        var provider = configuration[ProviderKey];
        var connectionString = configuration.GetConnectionString(ConnectionStringName);

        if (string.IsNullOrWhiteSpace(provider) || Is(provider, "Sqlite"))
        {
            cms.UseSqlite(string.IsNullOrWhiteSpace(connectionString) ? $"Data Source={Path.Combine(environment.ContentRootPath, "fluentcms.db")}" : connectionString);
            return true;
        }

        if (Is(provider, "PostgreSql"))
        {
            cms.UsePostgreSql(Required(connectionString, provider));
        }
        else if (Is(provider, "SqlServer"))
        {
            cms.UseSqlServer(Required(connectionString, provider));
        }
        else
        {
            throw new ReferenceHostException(ReferenceHostErrorCodes.UnknownDataProvider, $"{ProviderKey} is '{provider}'; use Sqlite, PostgreSql or SqlServer.");
        }

        return false;
    }

    // The image is set up by environment variables alone, so it cannot call ProtectKeysWithCertificate the way a host of
    // its own does. Before AddFluentCms, which keeps the ring loading on first use rather than at start. A previous certificate
    // only unprotects: the one encryptor is that of the current certificate, so a new key is never protected with an old one.
    private static void ProtectKeyRing(IServiceCollection services, ConfigurationManager configuration)
    {
        var path = configuration[KeyRingCertificatePathKey];
        // An entry whose every member is empty is absent, as an empty current Path is, so that the environment can blank one.
        var previous = configuration.GetSection(PreviousKeyRingCertificatesSection).GetChildren()
            .Where(entry => entry.AsEnumerable().Any(member => !string.IsNullOrWhiteSpace(member.Value)))
            .ToList();
        if (string.IsNullOrWhiteSpace(path))
        {
            if (previous.Count > 0)
            {
                throw new ReferenceHostException(ReferenceHostErrorCodes.KeyRingCertificateUnusable, $"{PreviousKeyRingCertificatesSection} is set without {KeyRingCertificatePathKey}; a previous certificate only reads the ring, so set the certificate that protects its new keys.");
            }

            return;
        }

        var certificate = LoadKeyRingCertificate(path, configuration[KeyRingCertificatePasswordKey]);
        var protection = services.AddDataProtection().ProtectKeysWithCertificate(certificate);
        if (previous.Count == 0)
        {
            return;
        }

        X509Certificate2[] readers = [.. previous.Select(LoadPreviousKeyRingCertificate)];
        protection.UnprotectKeysWithAnyCertificate(readers);
        services.AddSingleton<IInsecureDefaultSource>(provider => new PreviousKeyRingCertificatesReport([.. readers.Select(reader => reader.Thumbprint).Distinct(StringComparer.OrdinalIgnoreCase)], provider.GetRequiredService<IHostEnvironment>()));
    }

    private static X509Certificate2 LoadPreviousKeyRingCertificate(IConfigurationSection entry)
    {
        var key = $"{PreviousKeyRingCertificatesSection}:{entry.Key}:Path";
        var path = entry["Path"];
        return string.IsNullOrWhiteSpace(path)
            ? throw new ReferenceHostException(ReferenceHostErrorCodes.KeyRingCertificateUnusable, $"{key} is not set; each previous key ring certificate names its PKCS#12 file.")
            : LoadKeyRingCertificate(path, entry["Password"], key);
    }

    internal static X509Certificate2 LoadKeyRingCertificate(string path, string? password, string key = KeyRingCertificatePathKey)
    {
        X509Certificate2 certificate;
        try
        {
            // As the signing certificate is loaded: on Windows no key file is left in the user's profile.
            var storage = OperatingSystem.IsWindows() ? X509KeyStorageFlags.EphemeralKeySet : X509KeyStorageFlags.DefaultKeySet;
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password, storage);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new ReferenceHostException(ReferenceHostErrorCodes.KeyRingCertificateUnusable, $"{key} is '{path}', which cannot be read as a PKCS#12 file with this password: {exception.Message}");
        }

        // Data Protection encrypts the ring for the certificate's RSA key and needs the private key to read it back.
        using (var rsa = certificate.GetRSAPrivateKey())
        {
            if (rsa is null)
            {
                certificate.Dispose();
                throw new ReferenceHostException(ReferenceHostErrorCodes.KeyRingCertificateUnusable, $"{key} is '{path}', which holds no RSA private key.");
            }
        }

        return certificate;
    }

    private static bool Is(string provider, string name) => string.Equals(provider, name, StringComparison.OrdinalIgnoreCase);

    private static string Required(string? connectionString, string provider) =>
        string.IsNullOrWhiteSpace(connectionString)
            ? throw new ReferenceHostException(ReferenceHostErrorCodes.NoConnectionString, $"{provider} needs ConnectionStrings:{ConnectionStringName}.")
            : connectionString;
}
