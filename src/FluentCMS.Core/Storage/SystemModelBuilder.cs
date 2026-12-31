using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Storage.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenIddict.EntityFrameworkCore.Models;

namespace FluentCMS.Core.Storage;

// Maps the system tables that have a CLR class. Columns are the snake_case of the property names.
internal sealed class SystemModelBuilder(IStorageConventions conventions)
{
    private const int NameLength = StorageNames.NameLength;
    private const int StatusLength = 16;
    private const int RoleNameLength = 128;
    private const int RoleDescriptionLength = 512;
    private const int PermissionLength = 128;
    private const int SiteNameLength = 128;
    private const int SlugLength = 64;
    private const int JobTypeLength = 128;
    private const int QueueLength = 64;
    private const int LeaseOwnerLength = 128;
    private const int RecurringNameLength = 128;
    private const int CronLength = 128;
    private const int EventTypeLength = 256;
    private const int HandlerLength = 128;
    private const int ActorNameLength = 128;
    private const int ClientIdLength = 128;
    private const int ActionLength = 64;
    private const int TargetIdLength = 128;
    private const int TargetLabelLength = 256;
    private const int CorrelationIdLength = 128;
    private const int IpLength = 45;
    private const int TimeZoneLength = 64;
    private const int SharedHashLength = 64;
    private const int SettingKeyLength = 64;
    private const int HashLength = 64;
    private const int VersionLength = 64;
    private const int UserNameLength = 256;
    private const int EmailLength = 256;
    private const int PhoneLength = 32;
    private const int StampLength = 64;
    private const int ProviderLength = 128;
    private const int ClaimTypeLength = 256;
    private const int KeyNameLength = 128;
    private const int AlgorithmLength = 32;
    private const int FriendlyNameLength = 256;
    private const int DisplayNameLength = 128;
    private const int GroupNameLength = 64;
    private const int GroupDescriptionLength = 512;

    public void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Job>(MapJob);
        modelBuilder.Entity<JobAttempt>(MapJobAttempt);
        modelBuilder.Entity<RecurringJob>(MapRecurringJob);
        modelBuilder.Entity<LockRow>(MapLock);
        modelBuilder.Entity<OutboxMessage>(MapOutbox);
        modelBuilder.Entity<ActivityRow>(MapActivity);
        modelBuilder.Entity<ScheduleRow>(MapSchedule);
        modelBuilder.Entity<AutosaveRow>(MapAutosave);
        modelBuilder.Entity<SettingRow>(MapSetting);
        modelBuilder.Entity<PluginSiteRow>(MapPluginSite);
        modelBuilder.Entity<PluginStoreRow>(MapPluginStore);
        modelBuilder.Entity<SchemaHistoryRow>(MapSchemaHistory);
        modelBuilder.Entity<SchemaSourceRow>(MapSchemaSource);
        modelBuilder.Entity<Site>(MapSite);
        modelBuilder.Entity<SiteLocale>(MapSiteLocale);
        modelBuilder.Entity<Document>(MapDocument);
        modelBuilder.Entity<Reference>(MapReference);
        modelBuilder.Entity<ContentVersion>(MapVersion);
        MapEntryTable(modelBuilder, StorageNames.Entry, hasLocale: false);
        MapEntryTable(modelBuilder, StorageNames.EntryLocale, hasLocale: true);
        modelBuilder.Entity<EntryIndexRow>(MapEntryIndex);
        modelBuilder.Entity<EntryUniqueRow>(MapEntryUnique);
        modelBuilder.Entity<Role>(MapRole);
        modelBuilder.Entity<RoleGrant>(MapRoleGrant);
        modelBuilder.Entity<DefaultGrantRow>(MapDefaultGrant);
        modelBuilder.Entity<CmsUser>(MapUser);
        modelBuilder.Entity<CmsUserRole>(MapUserRole);
        modelBuilder.Entity<UserPreferenceRow>(MapUserPreference);
        modelBuilder.Entity<IdentityUserClaim<Guid>>(MapUserClaim);
        modelBuilder.Entity<IdentityUserLogin<Guid>>(MapUserLogin);
        modelBuilder.Entity<IdentityUserToken<Guid>>(MapUserToken);
        modelBuilder.Entity<Invitation>(MapInvitation);
        modelBuilder.Entity<ApiKey>(MapApiKey);
        modelBuilder.Entity<IdempotencyRow>(MapIdempotency);
        modelBuilder.Entity<CmsMember>(MapMember);
        modelBuilder.Entity<CmsMemberLogin>(MapMemberLogin);
        modelBuilder.Entity<CmsMemberToken>(MapMemberToken);
        modelBuilder.Entity<MemberGroup>(MapMemberGroup);
        modelBuilder.Entity<MemberGroupMember>(MapMemberGroupMember);

        // OpenIddict's own mapping, moved to the cms_oidc_* tables with snake_case columns and FluentCMS index names.
        modelBuilder.UseOpenIddict<Guid>();
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreApplication<Guid>>(entity => MapOidc(entity, StorageNames.OidcApplication));
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreAuthorization<Guid>>(entity => MapOidc(entity, StorageNames.OidcAuthorization));
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreScope<Guid>>(entity => MapOidc(entity, StorageNames.OidcScope));
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreToken<Guid>>(entity => MapOidc(entity, StorageNames.OidcToken));
        modelBuilder.Entity<SigningKey>(MapSigningKey);
        modelBuilder.Entity<DataProtectionKey>(MapDataProtectionKey);
    }

    // For the system stream only. EF puts seed data into a context's migrations and EnsureCreated even for a table
    // marked ExcludeFromMigrations, so on CmsDbContext it would insert the rows a second time.
    public static void ApplySeedData(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Site>().HasData(SiteSeed.Site());
        modelBuilder.Entity<SiteLocale>().HasData(SiteSeed.Locale());
        modelBuilder.Entity<Role>().HasData([.. RoleSeed.Roles(), SiteSeed.PublicRole()]);
        modelBuilder.Entity<RoleGrant>().HasData(RoleSeed.Permissions());
    }

    private void MapSite(EntityTypeBuilder<Site> entity)
    {
        entity.ToTable(StorageNames.Site);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(site => site.Id));
        entity.Property(site => site.Name).HasMaxLength(SiteNameLength);
        entity.Property(site => site.Slug).HasMaxLength(SlugLength);
        entity.Property(site => site.DefaultLocale).HasMaxLength(StorageNames.LocaleLength);

        entity.HasIndex(site => site.Slug).IsUnique().HasDatabaseName("uq_cms_site_slug");
    }

    private void MapSiteLocale(EntityTypeBuilder<SiteLocale> entity)
    {
        entity.ToTable(StorageNames.SiteLocale);
        MapColumnNames(entity);
        entity.HasKey(locale => new { locale.SiteId, locale.Code });
        entity.Property(locale => locale.Code).HasMaxLength(StorageNames.LocaleLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(locale => locale.Fallbacks));

        entity.HasOne<Site>().WithMany().HasForeignKey(locale => locale.SiteId).OnDelete(DeleteBehavior.Cascade);
    }

    private void MapDocument(EntityTypeBuilder<Document> entity)
    {
        entity.ToTable(StorageNames.Document);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(document => document.Id));
        entity.Property(document => document.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(document => document.Type).HasMaxLength(NameLength);
        entity.Property(document => document.Status).HasConversion<string>().HasMaxLength(StatusLength);

        entity.HasIndex(document => new { document.DocumentId, document.Locale })
            .IsUnique()
            .HasDatabaseName("uq_cms_document_document_locale");

        entity.HasIndex(document => new { document.Type, document.SiteId, document.DeletedAt })
            .HasDatabaseName("ix_cms_document_type_site");

        // The purge reads one type's trash in the order it was trashed. On deleted_at alone, SQLite took the index above
        // instead and sorted every document of the type.
        entity.HasIndex(document => new { document.Type, document.DeletedAt })
            .HasFilter("deleted_at IS NOT NULL")
            .HasDatabaseName("ix_cms_document_trash");

        // Trashed rows stay in the table; IgnoreQueryFilters() reads them.
        entity.HasQueryFilter(document => document.DeletedAt == null);
    }

    private void MapReference(EntityTypeBuilder<Reference> entity)
    {
        entity.ToTable(StorageNames.Reference);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(reference => reference.Id));
        entity.Property(reference => reference.SourceType).HasMaxLength(NameLength);
        entity.Property(reference => reference.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(reference => reference.Field).HasMaxLength(NameLength);
        entity.Property(reference => reference.TargetType).HasMaxLength(NameLength);

        entity.HasIndex(reference => new { reference.SourceType, reference.SourceDocumentId, reference.State, reference.Locale, reference.Field, reference.Position })
            .IsUnique()
            .HasDatabaseName("uq_cms_reference_source");

        entity.HasIndex(reference => new { reference.TargetType, reference.TargetId })
            .HasDatabaseName("ix_cms_reference_target");
    }

    private void MapVersion(EntityTypeBuilder<ContentVersion> entity)
    {
        entity.ToTable(StorageNames.Version);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(version => version.Id));
        entity.Property(version => version.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(version => version.StatusAfter).HasConversion<string>().HasMaxLength(StatusLength);
        entity.Property(version => version.AuthorKind).HasConversion<string>().HasMaxLength(StatusLength);
        entity.Property(version => version.AuthorName).HasMaxLength(ActorNameLength);
        entity.Property(version => version.Origin).HasConversion<string>().HasMaxLength(StatusLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(version => version.Snapshot));

        entity.HasIndex(version => new { version.DocumentId, version.Locale, version.Number })
            .IsUnique()
            .HasDatabaseName("uq_cms_version_document_locale_number");
    }

    // The rows of every document type, as property bags with the system columns of a content table, so that what reads and
    // writes the rows of a table reads and writes these (decision record 0017).
    private void MapEntryTable(ModelBuilder modelBuilder, string table, bool hasLocale)
    {
        modelBuilder.SharedTypeEntity<Dictionary<string, object>>(table, entity =>
        {
            entity.ToTable(table);
            conventions.ConfigureKey(entity.Property<Guid>(StorageNames.Id));
            entity.HasKey(StorageNames.Id);
            entity.Property<Guid>(StorageNames.DocumentId);
            entity.Property<Guid?>(StorageNames.SiteId);
            entity.Property<string>(StorageNames.Type).HasMaxLength(NameLength).IsRequired();
            entity.Property<short>(StorageNames.State);
            conventions.ConfigureJsonColumn(entity, entity.Property<string>(StorageNames.Data).IsRequired());

            if (hasLocale)
            {
                entity.Property<string>(StorageNames.Locale).HasMaxLength(StorageNames.LocaleLength).IsRequired();
                entity.HasIndex(StorageNames.DocumentId, StorageNames.Locale, StorageNames.State)
                    .IsUnique()
                    .HasDatabaseName("uq_cms__entry_i18n_document_locale_state");
                entity.HasIndex(StorageNames.Type, StorageNames.SiteId, StorageNames.Locale, StorageNames.State, StorageNames.DocumentId)
                    .HasDatabaseName("ix_cms__entry_i18n_type");
            }
            else
            {
                entity.HasIndex(StorageNames.DocumentId, StorageNames.State)
                    .IsUnique()
                    .HasDatabaseName("uq_cms__entry_document_state");
                entity.HasIndex(StorageNames.Type, StorageNames.SiteId, StorageNames.State, StorageNames.DocumentId)
                    .HasDatabaseName("ix_cms__entry_type");
            }
        });
    }

    private void MapEntryIndex(EntityTypeBuilder<EntryIndexRow> entity)
    {
        entity.ToTable(StorageNames.EntryIndex);
        MapColumnNames(entity);
        entity.HasKey(row => new { row.DocumentId, row.State, row.Locale, row.Field });
        entity.Property(row => row.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(row => row.Field).HasMaxLength(NameLength);
        entity.Property(row => row.Type).HasMaxLength(NameLength);
        conventions.ConfigureTextColumn(entity, entity.Property(row => row.TextValue).HasMaxLength(EntryIndexRow.TextLength));

        // A filter and a sort on an indexed field seek one of the two, whichever its type has its values in.
        entity.HasIndex(row => new { row.Type, row.Field, row.SiteId, row.Locale, row.State, row.HasValue, row.TextValue, row.DocumentId })
            .HasFilter("text_value IS NOT NULL")
            .HasDatabaseName("ix_cms__entry_index_text");

        entity.HasIndex(row => new { row.Type, row.Field, row.SiteId, row.Locale, row.State, row.HasValue, row.NumberValue, row.DocumentId })
            .HasFilter("number_value IS NOT NULL")
            .HasDatabaseName("ix_cms__entry_index_number");
    }

    private void MapEntryUnique(EntityTypeBuilder<EntryUniqueRow> entity)
    {
        entity.ToTable(StorageNames.EntryUnique);
        MapColumnNames(entity);
        entity.HasKey(row => new { row.DocumentId, row.Locale, row.Field });
        entity.Property(row => row.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(row => row.Field).HasMaxLength(NameLength);
        entity.Property(row => row.Type).HasMaxLength(NameLength);
        conventions.ConfigureTextColumn(entity, entity.Property(row => row.Value).HasMaxLength(EntryUniqueRow.ValueLength));

        entity.HasIndex(row => new { row.Type, row.Field, row.SiteId, row.Locale, row.Value })
            .IsUnique()
            .HasDatabaseName("uq_cms__entry_unique_value");
    }

    private void MapRole(EntityTypeBuilder<Role> entity)
    {
        entity.ToTable(StorageNames.Role);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(role => role.Id));
        entity.Property(role => role.Name).HasMaxLength(RoleNameLength);
        entity.Property(role => role.Description).HasMaxLength(RoleDescriptionLength);
        entity.Property(role => role.PermissionsVersion).IsConcurrencyToken();

        // A site's roles go with the site, and their grants with them.
        entity.HasOne<Site>().WithMany().HasForeignKey(role => role.SiteId).OnDelete(DeleteBehavior.Cascade);

        // A unique index treats nulls as distinct on some databases, so instance-wide and site roles get one each.
        entity.HasIndex(role => role.Name)
            .IsUnique()
            .HasFilter("site_id IS NULL")
            .HasDatabaseName("uq_cms_role_name");

        entity.HasIndex(role => new { role.SiteId, role.Name })
            .IsUnique()
            .HasFilter("site_id IS NOT NULL")
            .HasDatabaseName("uq_cms_role_site_name");
    }

    private void MapRoleGrant(EntityTypeBuilder<RoleGrant> entity)
    {
        entity.ToTable(StorageNames.RolePermission);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(grant => grant.Id));
        entity.Property(grant => grant.Permission).HasMaxLength(PermissionLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(grant => grant.Constraints));

        entity.HasOne<Role>().WithMany().HasForeignKey(grant => grant.RoleId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(grant => new { grant.RoleId, grant.Permission })
            .HasDatabaseName("ix_cms_role_permission_role_permission");
    }

    // One row per role and permission, so that of two instances that start together only one records a default.
    private static void MapDefaultGrant(EntityTypeBuilder<DefaultGrantRow> entity)
    {
        entity.ToTable(StorageNames.DefaultGrant);
        MapColumnNames(entity);
        entity.HasKey(row => new { row.RoleId, row.Permission });
        entity.Property(row => row.Permission).HasMaxLength(PermissionLength);
        entity.Property(row => row.Plugin).HasMaxLength(PluginSiteRow.PluginMaxLength);

        entity.HasOne<Role>().WithMany().HasForeignKey(row => row.RoleId).OnDelete(DeleteBehavior.Cascade);
    }

    private void MapUser(EntityTypeBuilder<CmsUser> entity)
    {
        entity.ToTable(StorageNames.User);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(user => user.Id));
        entity.Property(user => user.UserName).HasMaxLength(UserNameLength);
        entity.Property(user => user.NormalizedUserName).HasMaxLength(UserNameLength);
        entity.Property(user => user.Email).HasMaxLength(EmailLength);
        entity.Property(user => user.NormalizedEmail).HasMaxLength(EmailLength);
        entity.Property(user => user.PhoneNumber).HasMaxLength(PhoneLength);
        entity.Property(user => user.SecurityStamp).HasMaxLength(StampLength);
        entity.Property(user => user.ConcurrencyStamp).HasMaxLength(StampLength).IsConcurrencyToken();

        entity.HasIndex(user => user.NormalizedUserName)
            .IsUnique()
            .HasDatabaseName("uq_cms_user_normalized_user_name");

        // Invitations go by email, so an address belongs to one user.
        entity.HasIndex(user => user.NormalizedEmail)
            .IsUnique()
            .HasFilter("normalized_email IS NOT NULL")
            .HasDatabaseName("uq_cms_user_normalized_email");
    }

    private static void MapUserRole(EntityTypeBuilder<CmsUserRole> entity)
    {
        entity.ToTable(StorageNames.UserRole);
        MapColumnNames(entity);
        entity.HasKey(membership => new { membership.UserId, membership.RoleId });

        // A deleted role, or the site that held it, takes its members' hold on it along.
        entity.HasOne<CmsUser>().WithMany().HasForeignKey(membership => membership.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<Role>().WithMany().HasForeignKey(membership => membership.RoleId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(membership => membership.RoleId).HasDatabaseName("ix_cms_user_role_role");
    }

    // One row per user, which goes with the user. A culture name and an IANA time zone id are short.
    private static void MapUserPreference(EntityTypeBuilder<UserPreferenceRow> entity)
    {
        entity.ToTable(StorageNames.UserPreference);
        MapColumnNames(entity);
        entity.HasKey(row => row.UserId);
        entity.Property(row => row.Culture).HasMaxLength(UserPreferences.CultureLength);
        entity.Property(row => row.TimeZone).HasMaxLength(UserPreferences.TimeZoneLength);
        entity.Property(row => row.DateFormat).HasMaxLength(UserPreferences.CultureLength);
        entity.Property(row => row.NumberFormat).HasMaxLength(UserPreferences.CultureLength);

        entity.HasOne<CmsUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void MapUserClaim(EntityTypeBuilder<IdentityUserClaim<Guid>> entity)
    {
        entity.ToTable(StorageNames.UserClaim);
        MapColumnNames(entity);
        entity.HasKey(claim => claim.Id);
        entity.Property(claim => claim.ClaimType).HasMaxLength(ClaimTypeLength);

        entity.HasOne<CmsUser>().WithMany().HasForeignKey(claim => claim.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(claim => claim.UserId).HasDatabaseName("ix_cms_user_claim_user");
    }

    private static void MapUserLogin(EntityTypeBuilder<IdentityUserLogin<Guid>> entity)
    {
        entity.ToTable(StorageNames.UserLogin);
        MapColumnNames(entity);
        entity.HasKey(login => new { login.LoginProvider, login.ProviderKey });
        entity.Property(login => login.LoginProvider).HasMaxLength(ProviderLength);
        entity.Property(login => login.ProviderKey).HasMaxLength(ProviderLength);
        entity.Property(login => login.ProviderDisplayName).HasMaxLength(ProviderLength);

        entity.HasOne<CmsUser>().WithMany().HasForeignKey(login => login.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(login => login.UserId).HasDatabaseName("ix_cms_user_login_user");
    }

    private static void MapUserToken(EntityTypeBuilder<IdentityUserToken<Guid>> entity)
    {
        entity.ToTable(StorageNames.UserToken);
        MapColumnNames(entity);
        entity.HasKey(token => new { token.UserId, token.LoginProvider, token.Name });
        entity.Property(token => token.LoginProvider).HasMaxLength(ProviderLength);
        entity.Property(token => token.Name).HasMaxLength(ProviderLength);

        entity.HasOne<CmsUser>().WithMany().HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Cascade);
    }

    private void MapInvitation(EntityTypeBuilder<Invitation> entity)
    {
        entity.ToTable(StorageNames.Invitation);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(invitation => invitation.Id));
        entity.Property(invitation => invitation.Email).HasMaxLength(EmailLength);
        entity.Property(invitation => invitation.NormalizedEmail).HasMaxLength(EmailLength);
        entity.Property(invitation => invitation.TokenHash).HasMaxLength(HashLength);
        entity.Property(invitation => invitation.CreatedByKind).HasConversion<string>().HasMaxLength(StatusLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(invitation => invitation.RoleIds));

        entity.HasIndex(invitation => invitation.TokenHash)
            .IsUnique()
            .HasDatabaseName("uq_cms_invitation_token_hash");

        entity.HasIndex(invitation => invitation.NormalizedEmail)
            .HasDatabaseName("ix_cms_invitation_normalized_email");
    }

    private void MapApiKey(EntityTypeBuilder<ApiKey> entity)
    {
        entity.ToTable(StorageNames.ApiKey);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(key => key.Id));
        entity.Property(key => key.Name).HasMaxLength(KeyNameLength);
        entity.Property(key => key.Class).HasConversion(keyClass => ApiKeyFormat.Scope(keyClass), scope => ClassOf(scope)).HasMaxLength(StatusLength);
        entity.Property(key => key.KeyPrefix).HasMaxLength(ApiKeyFormat.LookupLength);
        entity.Property(key => key.KeyHash).HasMaxLength(HashLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(key => key.SiteIds));
        conventions.ConfigureJsonColumn(entity, entity.Property(key => key.TypeNames));
        conventions.ConfigureJsonColumn(entity, entity.Property(key => key.AllowedAddresses));
        entity.Property(key => key.PreviousKeyPrefix).HasMaxLength(ApiKeyFormat.LookupLength);
        entity.Property(key => key.PreviousKeyHash).HasMaxLength(HashLength);

        // A deleted role, or the site that held it, takes the keys bound to it along, as it does its users' hold on it.
        entity.HasOne<Role>().WithMany().HasForeignKey(key => key.RoleId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(key => key.RoleId).HasDatabaseName("ix_cms_api_key_role");

        entity.HasIndex(key => key.KeyPrefix).HasDatabaseName("ix_cms_api_key_key_prefix");
        entity.HasIndex(key => key.KeyHash).IsUnique().HasDatabaseName("uq_cms_api_key_key_hash");
        entity.HasIndex(key => key.PreviousKeyPrefix).HasDatabaseName("ix_cms_api_key_previous_key_prefix");
    }

    private void MapMember(EntityTypeBuilder<CmsMember> entity)
    {
        entity.ToTable(StorageNames.Member);

        // The address is the sign-in name, and a member has no phone number, no second factor and no lockout switch.
        string[] fixedByTheClass =
        [
            nameof(CmsMember.UserName),
            nameof(CmsMember.NormalizedUserName),
            nameof(CmsMember.PhoneNumber),
            nameof(CmsMember.PhoneNumberConfirmed),
            nameof(CmsMember.TwoFactorEnabled),
            nameof(CmsMember.LockoutEnabled),
        ];
        foreach (var name in fixedByTheClass)
        {
            entity.Ignore(name);
        }

        MapColumnNames(entity, except: fixedByTheClass);

        conventions.ConfigureKey(entity.Property(member => member.Id));
        entity.Property(member => member.Email).HasMaxLength(EmailLength).IsRequired();
        entity.Property(member => member.NormalizedEmail).HasMaxLength(EmailLength).IsRequired();
        entity.Property(member => member.SecurityStamp).HasMaxLength(StampLength);
        entity.Property(member => member.ConcurrencyStamp).HasMaxLength(StampLength).IsConcurrencyToken();
        entity.Property(member => member.DisplayName).HasMaxLength(DisplayNameLength);

        // One pool for the instance: an address is one member.
        entity.HasIndex(member => member.NormalizedEmail)
            .IsUnique()
            .HasDatabaseName("uq_cms_member_normalized_email");

        // The job that removes members who never verified reads by these.
        entity.HasIndex(member => new { member.EmailConfirmed, member.CreatedAt })
            .HasDatabaseName("ix_cms_member_email_confirmed_created_at");
    }

    // Identity's store asks for a login and a token that derive from its own types, which are the rows of the admin
    // users. A member's are rows of tables of their own, so they are no part of a hierarchy with those.
    private static void MapMemberLogin(EntityTypeBuilder<CmsMemberLogin> entity)
    {
        entity.HasBaseType((Type?)null);
        entity.ToTable(StorageNames.MemberLogin);
        MapColumnNames(entity);
        entity.HasKey(login => new { login.LoginProvider, login.ProviderKey });
        entity.Property(login => login.UserId).HasColumnName("member_id");
        entity.Property(login => login.LoginProvider).HasMaxLength(ProviderLength);
        entity.Property(login => login.ProviderKey).HasMaxLength(ProviderLength);
        entity.Property(login => login.ProviderDisplayName).HasMaxLength(ProviderLength);

        entity.HasOne<CmsMember>().WithMany().HasForeignKey(login => login.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(login => login.UserId).HasDatabaseName("ix_cms_member_login_member");
    }

    private static void MapMemberToken(EntityTypeBuilder<CmsMemberToken> entity)
    {
        entity.HasBaseType((Type?)null);
        entity.ToTable(StorageNames.MemberToken);
        MapColumnNames(entity);
        entity.HasKey(token => new { token.UserId, token.LoginProvider, token.Name });
        entity.Property(token => token.UserId).HasColumnName("member_id");
        entity.Property(token => token.LoginProvider).HasMaxLength(ProviderLength);
        entity.Property(token => token.Name).HasMaxLength(ProviderLength);

        entity.HasOne<CmsMember>().WithMany().HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Cascade);
    }

    private void MapMemberGroup(EntityTypeBuilder<MemberGroup> entity)
    {
        entity.ToTable(StorageNames.MemberGroup);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(group => group.Id));
        entity.Property(group => group.Name).HasMaxLength(GroupNameLength);
        entity.Property(group => group.Description).HasMaxLength(GroupDescriptionLength);

        // RoleService does not delete a role a group uses. A site that is deleted takes its roles along, and with them
        // the groups bound to those roles, as it does the API keys bound to them.
        entity.HasOne<Role>().WithMany().HasForeignKey(group => group.RoleId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(group => group.RoleId).HasDatabaseName("ix_cms_member_group_role");
        entity.HasIndex(group => group.Name).IsUnique().HasDatabaseName("uq_cms_member_group_name");
    }

    private static void MapMemberGroupMember(EntityTypeBuilder<MemberGroupMember> entity)
    {
        entity.ToTable(StorageNames.MemberGroupMember);
        MapColumnNames(entity);
        entity.HasKey(membership => new { membership.GroupId, membership.MemberId });

        entity.HasOne<MemberGroup>().WithMany().HasForeignKey(membership => membership.GroupId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<CmsMember>().WithMany().HasForeignKey(membership => membership.MemberId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(membership => membership.MemberId).HasDatabaseName("ix_cms_member_group_member_member");
    }

    private void MapIdempotency(EntityTypeBuilder<IdempotencyRow> entity)
    {
        entity.ToTable(StorageNames.Idempotency);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(row => row.Id));
        entity.Property(row => row.PrincipalKind).HasConversion<string>().HasMaxLength(StatusLength);
        entity.Property(row => row.KeyHash).HasMaxLength(HashLength);
        entity.Property(row => row.RequestHash).HasMaxLength(HashLength);

        // The claim of a key is this insert, so two requests that send it at once cannot both run.
        entity.HasIndex(row => new { row.SiteId, row.PrincipalKind, row.PrincipalId, row.KeyHash })
            .IsUnique()
            .HasDatabaseName("uq_cms_idempotency_key_scope");

        // For the retention job. No foreign key to the site: the rows expire on their own.
        entity.HasIndex(row => row.ExpiresAt)
            .HasDatabaseName("ix_cms_idempotency_key_expires_at");
    }

    private void MapOidc<T>(EntityTypeBuilder<T> entity, string table)
        where T : class
    {
        entity.ToTable(table);
        conventions.ConfigureKey(entity.Property("Id"));
        foreach (var property in entity.Metadata.GetProperties())
        {
            property.SetColumnName(StorageNames.Column(property.Name));
        }

        foreach (var index in entity.Metadata.GetIndexes())
        {
            var columns = string.Join('_', index.Properties.Select(property => StorageNames.Column(property.Name)));
            index.SetDatabaseName($"{(index.IsUnique ? "uq" : "ix")}_{table}_{columns}");
        }
    }

    private void MapSigningKey(EntityTypeBuilder<SigningKey> entity)
    {
        entity.ToTable(StorageNames.SigningKey);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(key => key.Id));
        entity.Property(key => key.Use).HasMaxLength(StatusLength);
        entity.Property(key => key.Algorithm).HasMaxLength(AlgorithmLength);

        // Of two instances that make the next key of a use at once, one is let in and the other reads the winner's.
        entity.HasIndex(key => new { key.Use, key.Sequence })
            .IsUnique()
            .HasDatabaseName("uq_cms_signing_key_use_sequence");
    }

    private void MapDataProtectionKey(EntityTypeBuilder<DataProtectionKey> entity)
    {
        entity.ToTable(StorageNames.DataProtectionKey);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(key => key.Id));
        entity.Property(key => key.FriendlyName).HasMaxLength(FriendlyNameLength);
    }

    private static ApiKeyClass ClassOf(string scope) =>
        Enum.GetValues<ApiKeyClass>().Single(keyClass => ApiKeyFormat.Scope(keyClass) == scope);

    private void MapJob(EntityTypeBuilder<Job> entity)
    {
        entity.ToTable(StorageNames.Job);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(job => job.Id));
        entity.Property(job => job.Type).HasMaxLength(JobTypeLength);
        entity.Property(job => job.Queue).HasMaxLength(QueueLength);
        entity.Property(job => job.Status).HasMaxLength(StatusLength);
        entity.Property(job => job.LeaseOwner).HasMaxLength(LeaseOwnerLength);
        entity.Property(job => job.LastError).HasMaxLength(Job.LastErrorMaxLength);
        entity.Property(job => job.Origin).HasConversion<string>().HasMaxLength(StatusLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(job => job.Payload));

        // In the order of the claim's ORDER BY, so that it seeks and does not sort, and over live jobs only, so that
        // finished ones are never walked. The claim must repeat this filter as literals for a database to use it.
        entity.HasIndex(job => new { job.Queue, job.Priority, job.RunAt, job.Id })
            .IsDescending(false, true, false, false)
            .HasFilter("status IN ('pending', 'running')")
            .HasDatabaseName("ix_cms_job_claim");

        entity.HasIndex(job => new { job.Status, job.LeaseUntil })
            .HasDatabaseName("ix_cms_job_status_lease");

        // In the order of the dead-letter list, newest first and then by id, and for the retention of succeeded and
        // dead-lettered jobs.
        entity.HasIndex(job => new { job.Status, job.CompletedAt, job.Id })
            .IsDescending(false, true, false)
            .HasDatabaseName("ix_cms_job_status_completed");
    }

    private static void MapJobAttempt(EntityTypeBuilder<JobAttempt> entity)
    {
        entity.ToTable(StorageNames.JobAttempt);
        MapColumnNames(entity);
        entity.HasKey(attempt => new { attempt.JobId, attempt.Attempt });
        entity.Property(attempt => attempt.Outcome).HasMaxLength(StatusLength);
        entity.Property(attempt => attempt.Error).HasMaxLength(Job.LastErrorMaxLength);

        entity.HasOne<Job>().WithMany().HasForeignKey(attempt => attempt.JobId).OnDelete(DeleteBehavior.Cascade);
    }

    private void MapRecurringJob(EntityTypeBuilder<RecurringJob> entity)
    {
        entity.ToTable(StorageNames.RecurringJob);
        MapColumnNames(entity);
        entity.HasKey(job => job.Name);
        entity.Property(job => job.Name).HasMaxLength(RecurringNameLength);
        entity.Property(job => job.Cron).HasMaxLength(CronLength);
        entity.Property(job => job.Type).HasMaxLength(JobTypeLength);
        entity.Property(job => job.Queue).HasMaxLength(QueueLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(job => job.Payload));
    }

    private static void MapLock(EntityTypeBuilder<LockRow> entity)
    {
        entity.ToTable(StorageNames.Lock);
        MapColumnNames(entity);
        entity.HasKey(row => row.Name);
        entity.Property(row => row.Name).HasMaxLength(LockRow.NameMaxLength);
        entity.Property(row => row.Owner).HasMaxLength(LeaseOwnerLength);
    }

    private void MapOutbox(EntityTypeBuilder<OutboxMessage> entity)
    {
        entity.ToTable(StorageNames.Outbox);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(message => message.Id));
        entity.Property(message => message.EventType).HasMaxLength(EventTypeLength);
        entity.Property(message => message.Handler).HasMaxLength(HandlerLength);
        entity.Property(message => message.Status).HasMaxLength(StatusLength);
        entity.Property(message => message.LeaseOwner).HasMaxLength(LeaseOwnerLength);
        entity.Property(message => message.LastError).HasMaxLength(Job.LastErrorMaxLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(message => message.Payload));

        // One row per event and handler, so a retry of the write that raised the event cannot add a second delivery.
        entity.HasIndex(message => new { message.EventId, message.Handler })
            .IsUnique()
            .HasDatabaseName("uq_cms_outbox_event_handler");

        // Over rows still to deliver only, in the order the drain takes them, so that delivered rows are never walked.
        entity.HasIndex(message => new { message.Sequence, message.Id })
            .HasFilter("status = 'pending'")
            .HasDatabaseName("ix_cms_outbox_pending");

        // Over rows still to deliver, by handler in the order the drain takes them, so that the claim of one handler's
        // rows seeks them and never walks the backlog of another.
        entity.HasIndex(message => new { message.Handler, message.Sequence, message.Id }, "ix_cms_outbox_handler_pending")
            .HasFilter("status = 'pending'");

        // For the prune of delivered rows.
        entity.HasIndex(message => message.DeliveredAt)
            .HasFilter("status = 'delivered'")
            .HasDatabaseName("ix_cms_outbox_delivered");

        // Over failed rows only, in the order of the dead-letter list, newest first and then by id. Named, since
        // ix_cms_outbox_pending has the same columns and an unnamed one would configure that.
        entity.HasIndex(message => new { message.Sequence, message.Id }, "ix_cms_outbox_failed")
            .IsDescending(true, false)
            .HasFilter("status = 'failed'");

        // For the prune of failed rows, which seeks those that failed before its time; the attempts tell the rows it keeps,
        // owed to a missing or disabled plugin, without a read of the row.
        entity.HasIndex(message => new { message.AvailableAt, message.Attempts })
            .HasFilter("status = 'failed'")
            .HasDatabaseName("ix_cms_outbox_failed_available_at");

        // For the purge of one handler's failed rows.
        entity.HasIndex(message => message.Handler)
            .HasFilter("status = 'failed'")
            .HasDatabaseName("ix_cms_outbox_failed_handler");
    }

    private void MapActivity(EntityTypeBuilder<ActivityRow> entity)
    {
        entity.ToTable(StorageNames.Activity);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(row => row.Id));
        entity.Property(row => row.ActorType).HasConversion<string>().HasMaxLength(StatusLength);
        entity.Property(row => row.ActorName).HasMaxLength(ActorNameLength);
        entity.Property(row => row.Origin).HasConversion<string>().HasMaxLength(StatusLength);
        entity.Property(row => row.ClientId).HasMaxLength(ClientIdLength);
        entity.Property(row => row.Action).HasMaxLength(ActionLength);
        entity.Property(row => row.TargetType).HasMaxLength(NameLength);
        entity.Property(row => row.TargetId).HasMaxLength(TargetIdLength);
        entity.Property(row => row.TargetLabel).HasMaxLength(TargetLabelLength);
        entity.Property(row => row.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(row => row.CorrelationId).HasMaxLength(CorrelationIdLength);
        entity.Property(row => row.Ip).HasMaxLength(IpLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(row => row.Details));

        // No foreign key to the site: the log outlives what it describes, and the retention job removes it by age.
        entity.HasIndex(row => new { row.SiteId, row.OccurredAt })
            .HasDatabaseName("ix_cms_activity_site_occurred");

        // For the retention job, which takes the oldest rows of every site that has no age of its own.
        entity.HasIndex(row => row.OccurredAt)
            .HasDatabaseName("ix_cms_activity_occurred");

        entity.HasIndex(row => new { row.TargetType, row.TargetId })
            .HasDatabaseName("ix_cms_activity_target");

        entity.HasIndex(row => row.ActorId)
            .HasDatabaseName("ix_cms_activity_actor");
    }

    private void MapSchedule(EntityTypeBuilder<ScheduleRow> entity)
    {
        entity.ToTable(StorageNames.Schedule);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(row => row.Id));
        entity.Property(row => row.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(row => row.Action).HasMaxLength(StatusLength);
        entity.Property(row => row.TimeZone).HasMaxLength(TimeZoneLength);
        entity.Property(row => row.Status).HasMaxLength(StatusLength);
        entity.Property(row => row.SharedHash).HasMaxLength(SharedHashLength);
        entity.Property(row => row.Error).HasMaxLength(ScheduleRow.ErrorMaxLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(row => row.Claims));

        // A reschedule moves the pending row, so there is never a second one to run for the same action.
        entity.HasIndex(row => new { row.DocumentId, row.Locale, row.Action })
            .IsUnique()
            .HasFilter("status = 'pending'")
            .HasDatabaseName("uq_cms_schedule_pending");

        // For the lookup of what an entry has scheduled, and for its purge.
        entity.HasIndex(row => row.DocumentId)
            .HasDatabaseName("ix_cms_schedule_document");
    }

    private void MapAutosave(EntityTypeBuilder<AutosaveRow> entity)
    {
        entity.ToTable(StorageNames.Autosave);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(row => row.Id));
        entity.Property(row => row.Type).HasMaxLength(NameLength);
        entity.Property(row => row.Locale).HasMaxLength(StorageNames.LocaleLength);
        entity.Property(row => row.Stamp).IsConcurrencyToken();

        entity.HasOne<CmsUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<Site>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Cascade);

        entity.HasIndex(row => new { row.UserId, row.SiteId, row.Type, row.EntryId, row.Locale })
            .IsUnique()
            .HasDatabaseName("uq_cms_autosave_key");

        entity.HasIndex(row => row.SiteId).HasDatabaseName("ix_cms_autosave_site");

        // For the purge of an entry and for the daily prune.
        entity.HasIndex(row => row.EntryId).HasDatabaseName("ix_cms_autosave_entry");
        entity.HasIndex(row => row.UpdatedAt).HasDatabaseName("ix_cms_autosave_updated_at");
    }

    private void MapSetting(EntityTypeBuilder<SettingRow> entity)
    {
        entity.ToTable(StorageNames.Setting);
        MapColumnNames(entity);
        conventions.ConfigureKey(entity.Property(row => row.Id));
        entity.Property(row => row.Key).HasMaxLength(SettingKeyLength);
        conventions.ConfigureJsonColumn(entity, entity.Property(row => row.Json));

        // A site's settings go with the site.
        entity.HasOne<Site>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Cascade);

        // A unique index treats nulls as distinct on some databases, so the instance defaults and the site rows get one each.
        entity.HasIndex(row => row.Key)
            .IsUnique()
            .HasFilter("site_id IS NULL")
            .HasDatabaseName("uq_cms_setting_instance_key");

        entity.HasIndex(row => new { row.SiteId, row.Key })
            .IsUnique()
            .HasFilter("site_id IS NOT NULL")
            .HasDatabaseName("uq_cms_setting_site_key");
    }

    // A plugin's rows go with the site; a plugin that is no longer registered keeps its rows, which say nothing then.
    private static void MapPluginSite(EntityTypeBuilder<PluginSiteRow> entity)
    {
        entity.ToTable(StorageNames.PluginSite);
        MapColumnNames(entity);
        entity.HasKey(row => new { row.Plugin, row.SiteId });
        entity.Property(row => row.Plugin).HasMaxLength(PluginSiteRow.PluginMaxLength);

        entity.HasOne<Site>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Cascade);
    }

    // A plugin's values belong to the instance, not to a site, so no deletion of a site touches them.
    private static void MapPluginStore(EntityTypeBuilder<PluginStoreRow> entity)
    {
        entity.ToTable(StorageNames.PluginStore);
        MapColumnNames(entity);
        entity.HasKey(row => new { row.Plugin, row.Key });
        entity.Property(row => row.Plugin).HasMaxLength(PluginSiteRow.PluginMaxLength);
        entity.Property(row => row.Key).HasMaxLength(PluginStoreRow.KeyMaxLength);
        entity.Property(row => row.Value).HasMaxLength(PluginStoreRow.ValueMaxLength);
    }

    private static void MapSchemaHistory(EntityTypeBuilder<SchemaHistoryRow> entity)
    {
        entity.ToTable(StorageNames.SchemaHistory);
        MapColumnNames(entity);
        entity.Property(row => row.Hash).HasMaxLength(HashLength);
        entity.Property(row => row.FluentcmsVersion).HasMaxLength(VersionLength).HasColumnName("fluentcms_version");
        entity.Property(row => row.Source).HasMaxLength(StorageNames.NameLength);
    }

    private static void MapSchemaSource(EntityTypeBuilder<SchemaSourceRow> entity)
    {
        entity.ToTable(StorageNames.SchemaSource);
        entity.HasKey(row => row.Name);
        MapColumnNames(entity);
        entity.Property(row => row.Name).HasMaxLength(StorageNames.NameLength);
    }

    private static void MapColumnNames<T>(EntityTypeBuilder<T> entity, params string[] except)
        where T : class
    {
        foreach (var property in typeof(T).GetProperties().Where(property => !except.Contains(property.Name, StringComparer.Ordinal)))
        {
            entity.Property(property.Name).HasColumnName(StorageNames.Column(property.Name));
        }
    }
}
