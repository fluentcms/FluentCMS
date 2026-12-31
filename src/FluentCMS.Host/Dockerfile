# syntax=docker/dockerfile:1
# The reference host. Build from the repository root, for one platform or both:
#   docker build -f src/FluentCMS.Host/Dockerfile -t fluentcms .
#   docker buildx build -f src/FluentCMS.Host/Dockerfile --platform linux/amd64,linux/arm64 -t fluentcms .

# The SDK runs on the build machine and compiles for the target, so no emulation is needed for the other architecture.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
ARG TARGETARCH
WORKDIR /src

# Directory.Build.targets too: the one of admin/src imports it.
COPY global.json nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY docs/resources/icon.png docs/resources/
# Every project the host references, directly or not; restore skips one that is missing, and the publish then fails.
COPY src/FluentCMS.Sdk/FluentCMS.Sdk.csproj src/FluentCMS.Sdk/
COPY src/FluentCMS.Plugins.Abstractions/FluentCMS.Plugins.Abstractions.csproj src/FluentCMS.Plugins.Abstractions/
COPY src/FluentCMS.Core/FluentCMS.Core.csproj src/FluentCMS.Core/
COPY src/FluentCMS.Generators/FluentCMS.Generators.csproj src/FluentCMS.Generators/
COPY src/FluentCMS.Analyzers/FluentCMS.Analyzers.csproj src/FluentCMS.Analyzers/
COPY src/FluentCMS.Data.PostgreSql/FluentCMS.Data.PostgreSql.csproj src/FluentCMS.Data.PostgreSql/
COPY src/FluentCMS.Data.Sqlite/FluentCMS.Data.Sqlite.csproj src/FluentCMS.Data.Sqlite/
COPY src/FluentCMS.Data.SqlServer/FluentCMS.Data.SqlServer.csproj src/FluentCMS.Data.SqlServer/
COPY src/plugins/FluentCMS.Plugins.AiAssist/FluentCMS.Plugins.AiAssist.csproj src/plugins/FluentCMS.Plugins.AiAssist/
COPY src/plugins/FluentCMS.Plugins.ContentTypes/FluentCMS.Plugins.ContentTypes.csproj src/plugins/FluentCMS.Plugins.ContentTypes/
COPY src/plugins/FluentCMS.Plugins.GraphQL/FluentCMS.Plugins.GraphQL.csproj src/plugins/FluentCMS.Plugins.GraphQL/
COPY src/plugins/FluentCMS.Plugins.Mcp/FluentCMS.Plugins.Mcp.csproj src/plugins/FluentCMS.Plugins.Mcp/
COPY src/plugins/FluentCMS.Plugins.Media/FluentCMS.Plugins.Media.csproj src/plugins/FluentCMS.Plugins.Media/
COPY src/plugins/FluentCMS.Plugins.Media.S3/FluentCMS.Plugins.Media.S3.csproj src/plugins/FluentCMS.Plugins.Media.S3/
COPY src/plugins/FluentCMS.Plugins.MultiSite/FluentCMS.Plugins.MultiSite.csproj src/plugins/FluentCMS.Plugins.MultiSite/
COPY src/plugins/FluentCMS.Plugins.Search/FluentCMS.Plugins.Search.csproj src/plugins/FluentCMS.Plugins.Search/
COPY src/plugins/FluentCMS.Plugins.Webhooks/FluentCMS.Plugins.Webhooks.csproj src/plugins/FluentCMS.Plugins.Webhooks/
COPY src/plugins/FluentCMS.Plugins.Workflows/FluentCMS.Plugins.Workflows.csproj src/plugins/FluentCMS.Plugins.Workflows/
COPY samples/Blog/Blog.csproj samples/Blog/
# The admin of /admin (admin spec 6.1). The publish compiles the WebAssembly app with the SDK alone: no Node, no workload.
COPY admin/src/FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj admin/src/FluentCMS.Admin.Abstractions/
COPY admin/src/FluentCMS.Admin/FluentCMS.Admin.csproj admin/src/FluentCMS.Admin/
COPY admin/src/FluentCMS.Admin.Administration/FluentCMS.Admin.Administration.csproj admin/src/FluentCMS.Admin.Administration/
COPY admin/src/FluentCMS.Admin.App/FluentCMS.Admin.App.csproj admin/src/FluentCMS.Admin.App/
COPY admin/src/FluentCMS.Admin.Editor/FluentCMS.Admin.Editor.csproj admin/src/FluentCMS.Admin.Editor/
COPY admin/src/FluentCMS.Admin.Hosting/FluentCMS.Admin.Hosting.csproj admin/src/FluentCMS.Admin.Hosting/
COPY admin/src/FluentCMS.Admin.RichText/FluentCMS.Admin.RichText.csproj admin/src/FluentCMS.Admin.RichText/
# Every admin half the app references, under admin/src/plugins/, by its own folder, so that a new half needs no line here.
COPY --parents admin/src/plugins/*/*.csproj ./
COPY src/FluentCMS.Host/FluentCMS.Host.csproj src/FluentCMS.Host/
RUN dotnet restore src/FluentCMS.Host/FluentCMS.Host.csproj -a $TARGETARCH

# The admin app publishes both as static files next to it, and the image holds them in its application folder.
COPY LICENSE THIRD-PARTY-NOTICES.md ./
COPY src/ src/
COPY samples/Blog/ samples/Blog/
COPY admin/src/ admin/src/
# The documentation the MCP plugin embeds, when eng/docs-llms.cs wrote it before the build (as CI and Publish do); the
# pattern matches nothing without it, and the plugin then serves none.
COPY --parents artifacts/docs/mcp/docs.json.g[z] ./
# The Publish workflow passes the version of the release; without it the host is the 1.5.0-dev of a local build.
ARG VERSION
RUN dotnet publish src/FluentCMS.Host/FluentCMS.Host.csproj -c Release -a $TARGETARCH --no-restore -o /app -p:UseAppHost=false \
        ${VERSION:+-p:Version=$VERSION} \
    && mkdir /data

# Chiseled: no shell, no package manager, a non-root user. The extra variant adds ICU and time zone data, which
# localized content and schedules in a time zone need.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8
LABEL org.opencontainers.image.title="FluentCMS" \
      org.opencontainers.image.description="The reference host of FluentCMS, a headless CMS for .NET: the Delivery and Management APIs, the authorization server and health probes, configured by environment variables." \
      org.opencontainers.image.source="https://github.com/fluentcms/FluentCMS" \
      org.opencontainers.image.licenses="MIT"
WORKDIR /app
COPY --from=build /app .
COPY --from=build /src/LICENSE /src/THIRD-PARTY-NOTICES.md ./
COPY --from=build --chown=$APP_UID:$APP_UID /data /data

# SQLite and the media files of the local storage in the /data volume with no configuration. No Production refusal is
# lifted here, so a run with nothing else set stops and names what to set; docs/docker.md shows the settings, and the
# opt-ins of an evaluation run.
ENV ConnectionStrings__FluentCms="Data Source=/data/fluentcms.db"
ENV FluentCms__Media__Local__Root=/data/media
VOLUME /data
EXPOSE 8080
USER $APP_UID

HEALTHCHECK --interval=30s --timeout=10s --start-period=30s --retries=3 CMD ["dotnet", "/app/FluentCMS.Host.dll", "--probe"]
ENTRYPOINT ["dotnet", "/app/FluentCMS.Host.dll"]
