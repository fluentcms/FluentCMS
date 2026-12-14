using FluentCMS.Core.Commands;
using FluentCMS.Core.Diagnostics;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.KeyManagement.Internal;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static FluentCMS.Core.IntegrationTests.Diagnostics.StoredKeys;

namespace FluentCMS.Core.IntegrationTests.Diagnostics;

// 'fluentcms keyring revoke': a host whose encryptor came after two keys were stored in plaintext, and a third that is
// revoked already (#4112).
public sealed class KeyringRevokeTests : IAsyncDisposable
{
    private readonly FluentCmsTestHost _host = new FluentCmsTestHost()
        .WithServices(services => services.Configure<KeyManagementOptions>(options => options.XmlEncryptor = new SealingXmlEncryptor()));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task UnencryptedKeysAreNamedWithoutYesAndRevokedWithIt()
    {
        var (first, second) = StorePlaintextKeys();

        var dry = await _host.RunCommandAsync("keyring", "revoke", "--unencrypted");

        dry.ExitCode.ShouldBe(CommandExitCodes.Failure);
        dry.Output.ShouldContain($"  {second:D}: made ");
        dry.Output.IndexOf($"{second:D}", StringComparison.Ordinal).ShouldBeLessThan(dry.Output.IndexOf($"{first:D}", StringComparison.Ordinal));
        dry.Output.ShouldNotContain(KeyMaterial);
        dry.Error.ShouldContain($"{CommandErrorCodes.RingKeyRevocationNotConfirmed}: nothing was revoked.");
        dry.Error.ShouldContain("fluentcms keyring revoke --unencrypted --yes");
        StoredKeyRing.PlaintextKeys(Repository().GetAllElements()).Count.ShouldBe(2);

        var revoked = await _host.RunCommandAsync("keyring", "revoke", "--unencrypted", "--yes");

        revoked.ExitCode.ShouldBe(CommandExitCodes.Success, revoked.Error);
        revoked.Output.ShouldContain("Revoked 2 keys of the key ring. Restart every instance now");
        StoredKeyRing.PlaintextKeys(Repository().GetAllElements()).ShouldBeEmpty();
        var revokedKeys = _host.Services.GetRequiredService<IKeyManager>().GetAllKeys().Where(key => key.IsRevoked).Select(key => key.KeyId).ToList();
        (revokedKeys.Count, revokedKeys.Contains(first), revokedKeys.Contains(second)).ShouldBe((3, true, true));
        (await _host.Services.GetRequiredService<StartupReportFactory>().CreateAsync(Token)).InsecureDefaults.Select(item => item.Id).ShouldNotContain(StartupReportFactory.StoredKeysUnencrypted);
        await using var scope = _host.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<ActivityRow>().SingleAsync(row => row.Action == KeyringRevokeCommand.Action, Token);
        row.Details!.ShouldContain($"{first:D}");

        (await _host.RunCommandAsync("keyring", "revoke", "--unencrypted")).Output.ShouldContain("nothing to revoke");
    }

    [Fact]
    public async Task OneKeyIsRevokedByItsId()
    {
        var (first, second) = StorePlaintextKeys();

        var revoked = await _host.RunCommandAsync("keyring", "revoke", "--key", first.ToString("D"), "--yes");

        revoked.ExitCode.ShouldBe(CommandExitCodes.Success, revoked.Error);
        StoredKeyRing.PlaintextKeys(Repository().GetAllElements()).ShouldBe([second]);
        (await _host.RunCommandAsync("keyring", "revoke", "--key", first.ToString("D"))).Output.ShouldContain("is already revoked; nothing to revoke");
    }

    [Fact]
    public async Task TheDefaultKeyAnUnknownOneAndNoChoiceAreRefused()
    {
        StorePlaintextKeys();
        var defaultKey = _host.Services.GetRequiredService<IKeyRingProvider>().GetCurrentKeyRing().DefaultKeyId;

        var refused = await _host.RunCommandAsync("keyring", "revoke", "--key", defaultKey.ToString("D"), "--yes");
        refused.ExitCode.ShouldBe(CommandExitCodes.BadUsage);
        refused.Error.ShouldContain($"{CommandErrorCodes.DefaultRingKey}: the key {defaultKey:D} is the default key of the key ring, so nothing was revoked");

        var unknown = await _host.RunCommandAsync("keyring", "revoke", "--key", Guid.NewGuid().ToString("D"), "--yes");
        unknown.ExitCode.ShouldBe(CommandExitCodes.Failure);
        unknown.Error.ShouldContain($"{CommandErrorCodes.UnknownRingKey}: ");

        (await _host.RunCommandAsync("keyring", "revoke", "--yes")).ExitCode.ShouldBe(CommandExitCodes.BadUsage);
        (await _host.RunCommandAsync("keyring", "revoke", "--unencrypted", "--key", defaultKey.ToString("D"))).ExitCode.ShouldBe(CommandExitCodes.BadUsage);

        _host.Services.GetRequiredService<IKeyManager>().GetAllKeys().Count(key => key.IsRevoked).ShouldBe(1);
    }

    // A default key made under the encryptor, two plaintext keys stored before it, the older of them second, and one revoked.
    private (Guid First, Guid Second) StorePlaintextKeys()
    {
        _host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("payload");
        var repository = Repository();
        var now = DateTimeOffset.UtcNow;
        var (first, second, revoked) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        repository.StoreElement(PlaintextKey(first, now.AddDays(-2)), "first");
        repository.StoreElement(PlaintextKey(second, now.AddDays(-3)), "second");
        repository.StoreElement(PlaintextKey(revoked, now.AddDays(-4)), "revoked");
        repository.StoreElement(Revocation(revoked.ToString(), now), "revocation");
        return (first, second);
    }

    private IXmlRepository Repository() => _host.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository!;
}
