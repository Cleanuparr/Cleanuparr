using Cleanuparr.Domain.Enums;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Models.Configuration;

public sealed class DownloadClientTypeNameExtensionsTests
{
    [Fact]
    public void SupportsAuthField_QBittorrent_SupportsApiKey()
    {
        DownloadClientTypeName.qBittorrent.SupportsAuthField(DownloadClientAuthField.ApiKey).ShouldBeTrue();
    }

    [Fact]
    public void SupportsAuthField_QBittorrent_StillSupportsUsernameAndPassword()
    {
        DownloadClientTypeName.qBittorrent.SupportsAuthField(DownloadClientAuthField.Username).ShouldBeTrue();
        DownloadClientTypeName.qBittorrent.SupportsAuthField(DownloadClientAuthField.Password).ShouldBeTrue();
    }

    [Fact]
    public void RequiresAuthField_QBittorrentApiKey_IsFalse()
    {
        DownloadClientTypeName.qBittorrent.RequiresAuthField(DownloadClientAuthField.ApiKey).ShouldBeFalse();
    }

    [Fact]
    public void SupportsApiKeyAndCredentials_QBittorrent_IsTrue()
    {
        DownloadClientTypeName.qBittorrent.SupportsApiKeyAndCredentials().ShouldBeTrue();
    }

    [Fact]
    public void SupportsApiKeyAndCredentials_Sabnzbd_IsFalse()
    {
        DownloadClientTypeName.Sabnzbd.SupportsApiKeyAndCredentials().ShouldBeFalse();
    }

    [Fact]
    public void SupportsApiKeyAndCredentials_Transmission_IsFalse()
    {
        DownloadClientTypeName.Transmission.SupportsApiKeyAndCredentials().ShouldBeFalse();
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Sabnzbd)]
    public void UsesDedicatedHttpAuthFields_AppLoginClients_IsTrue(DownloadClientTypeName typeName)
    {
        typeName.UsesDedicatedHttpAuthFields().ShouldBeTrue();
        typeName.SupportsAuthField(DownloadClientAuthField.HttpAuthUsername).ShouldBeTrue();
        typeName.SupportsAuthField(DownloadClientAuthField.HttpAuthPassword).ShouldBeTrue();
    }

    [Theory]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    public void UsesDedicatedHttpAuthFields_ReuseClients_IsFalse(DownloadClientTypeName typeName)
    {
        typeName.UsesDedicatedHttpAuthFields().ShouldBeFalse();
    }

    [Fact]
    public void ApiKeyConflictsWithHttpAuth_QBittorrent_IsTrue()
    {
        DownloadClientTypeName.qBittorrent.ApiKeyConflictsWithHttpAuth().ShouldBeTrue();
    }

    [Fact]
    public void ApiKeyConflictsWithHttpAuth_Sabnzbd_IsFalse()
    {
        DownloadClientTypeName.Sabnzbd.ApiKeyConflictsWithHttpAuth().ShouldBeFalse();
    }

    [Fact]
    public void ApiKeyConflictsWithHttpAuth_Transmission_IsFalse()
    {
        DownloadClientTypeName.Transmission.ApiKeyConflictsWithHttpAuth().ShouldBeFalse();
    }

    [Fact]
    public void SupportsAuthField_Amule_OnlySupportsPassword()
    {
        DownloadClientTypeName.Amule.SupportsAuthField(DownloadClientAuthField.Password).ShouldBeTrue();
        DownloadClientTypeName.Amule.SupportsAuthField(DownloadClientAuthField.Username).ShouldBeFalse();
        DownloadClientTypeName.Amule.SupportsAuthField(DownloadClientAuthField.ApiKey).ShouldBeFalse();
    }

    [Fact]
    public void RequiresAuthField_AmulePassword_IsTrue()
    {
        DownloadClientTypeName.Amule.RequiresAuthField(DownloadClientAuthField.Password).ShouldBeTrue();
    }

    [Fact]
    public void ClientType_Amule_IsTorrent()
    {
        DownloadClientTypeName.Amule.ClientType().ShouldBe(DownloadClientType.Torrent);
    }

    [Theory]
    [InlineData(DownloadClientCapability.QueueCheck)]
    [InlineData(DownloadClientCapability.FileBlocking)]
    [InlineData(DownloadClientCapability.OrphanClaims)]
    [InlineData(DownloadClientCapability.SeedingCleanup)]
    [InlineData(DownloadClientCapability.ErrorRecovery)]
    public void SupportsCapability_Amule_SupportsCapability(DownloadClientCapability capability)
    {
        DownloadClientTypeName.Amule.SupportsCapability(capability).ShouldBeTrue();
    }

    [Theory]
    [InlineData(DownloadClientCapability.Unlinked)]
    [InlineData(DownloadClientCapability.SeedersFiltering)]
    [InlineData(DownloadClientCapability.DeadTorrent)]
    [InlineData(DownloadClientCapability.TagFiltering)]
    [InlineData(DownloadClientCapability.IgnoreSeeders)]
    public void SupportsCapability_Amule_DoesNotSupportCapability(DownloadClientCapability capability)
    {
        DownloadClientTypeName.Amule.SupportsCapability(capability).ShouldBeFalse();
    }

    [Fact]
    public void SupportsHttpAuth_Amule_IsFalse()
    {
        DownloadClientTypeName.Amule.SupportsHttpAuth().ShouldBeFalse();
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Sabnzbd)]
    public void SupportsHttpAuth_OtherClients_IsTrue(DownloadClientTypeName typeName)
    {
        typeName.SupportsHttpAuth().ShouldBeTrue();
    }
}
